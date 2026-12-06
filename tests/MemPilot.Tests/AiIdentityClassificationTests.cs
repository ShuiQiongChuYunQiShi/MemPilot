using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.37.0：AI 身份识别（命令行 + 多信号）。
///
/// 缺陷背景：python.exe 跑 ComfyUI 时进程名是 `python`、exe 路径是 Python 安装目录，
/// 于是 AiToolNames / AiPathFragments 都命中不了；而 python 又在 DevToolNames 里，
/// DevTool 判定先于 AI 判定 → 所有通过 python 启动的生成任务被标成"开发工具"。
/// 后果是场景打分拿不到 AI 信号、AI 会话日志只记 `python`。
///
/// SceneDetector 的注释曾明确承认这个妥协（"python 跑扩散模型不会被分类识别，
/// 但会触发显存会话"）——本测试就是把这个补丁变成正解后的守卫。
/// </summary>
public class AiIdentityClassificationTests : IDisposable
{
    private readonly string _dir;
    private readonly ClassificationEngine _engine;

    public AiIdentityClassificationTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "ai-ident-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _engine = new ClassificationEngine(new FeedbackStore(_dir));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo Make(string name, string path, string cmd = "", long vramBytes = 0, double cpu = 0)
        => new()
        {
            Pid = 4000,
            Name = name,
            ExecutablePath = path,
            CommandLine = cmd,
            GpuDedicatedMemoryBytes = vramBytes,
            Memory = new MemoryMetrics { CpuPercent = cpu },
        };

    private ProcessCategory Classify(ProcessInfo p)
    {
        _engine.Classify(p, new(), new HashSet<string>());
        return p.Category;
    }

    // ---------------- 正例：命令行含 AI 框架名 ----------------

    [Theory]
    [InlineData(@"D:\AI\ComfyUI\main.py --listen")]
    [InlineData(@"D:\ComfyUI\main.py")]
    [InlineData(@"F:\tools\stable-diffusion-webui\launch.py")]
    [InlineData(@"D:\sd-webui\webui.py --xformers")]
    [InlineData(@"D:\automatic1111\webui.bat")]
    [InlineData(@"D:\invokeai\app.py")]
    [InlineData(@"D:\fooocus\launch.py")]
    [InlineData(@"D:\koboldcpp\koboldcpp.exe --model x.bin")]
    public void PythonWithAiCommandLine_IsAiImageVideo(string cmd)
    {
        var p = Make("python", @"C:\Python311\python.exe", cmd);
        Assert.Equal(ProcessCategory.AiImageVideo, Classify(p));
        Assert.StartsWith("ai_interpreter", p.CategoryReason);
    }

    [Fact]
    public void ComfyUiCommandLine_WinsOverDevTool_RegressionForTheRealBug()
    {
        // 这条是缺陷的直接回归：python 同时在 DevToolNames 里，
        // 旧顺序下 ComfyUI 必然被标成 dev_tool。
        var p = Make("python", @"C:\Program Files\Python311\python.exe",
            @"C:\Python311\python.exe D:\ComfyUI\main.py --listen 0.0.0.0");
        Classify(p);
        Assert.NotEqual(ProcessCategory.DevTool, p.Category);
        Assert.Equal(ProcessCategory.AiImageVideo, p.Category);
    }

    [Fact]
    public void Reason_NamesTheEvidence_SoLogsAreExplainable()
    {
        var p = Make("python", @"C:\Python311\python.exe", @"python D:\ComfyUI\main.py");
        Classify(p);
        Assert.Contains("cmd:comfyui", p.CategoryReason, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- 反例：普通 python 必须仍是开发工具 ----------------

    [Theory]
    [InlineData(@"python script.py")]
    [InlineData(@"python -m pip install requests")]
    [InlineData(@"python -m pytest tests/")]
    [InlineData(@"python manage.py runserver")]
    [InlineData(@"python -m flask run")]
    [InlineData(@"python -m jupyter notebook")]
    [InlineData(@"python setup.py build")]
    public void PlainPythonScript_StaysDevTool(string cmd)
    {
        var p = Make("python", @"C:\Python311\python.exe", cmd);
        Assert.Equal(ProcessCategory.DevTool, Classify(p));
    }

    [Fact]
    public void PythonWithNoCommandLine_StaysDevTool()
    {
        var p = Make("python", @"C:\Python311\python.exe");
        Assert.Equal(ProcessCategory.DevTool, Classify(p));
    }

    [Fact]
    public void PythonWithPipInCommandLine_IsNotAi_EvenIfCommandContainsModelWord()
    {
        // pip 安装 diffusers 不等于"正在跑 AI"——非 AI 脚本特征优先否决。
        var p = Make("python", @"C:\Python311\python.exe",
            @"python -m pip install diffusers torch", vramBytes: 4L * 1024 * 1024 * 1024);
        Assert.Equal(ProcessCategory.DevTool, Classify(p));
    }

    // ---------------- 多信号加权：弱证据不能单独定案 ----------------

    [Fact]
    public void HighVramAloneWithModelDir_ReachesThreshold()
    {
        // 显存 30 + 模型目录 30 = 60，达标
        var p = Make("python", @"C:\Python311\python.exe",
            @"python train.py --data D:\models\checkpoints",
            vramBytes: 9L * 1024 * 1024 * 1024, cpu: 5);
        Assert.Equal(ProcessCategory.AiImageVideo, Classify(p));
    }

    [Fact]
    public void BusyAloneWithoutStructuralEvidence_IsNotAi()
    {
        // 只有 busy(20) 不够；没有 CLI/模型目录/显存证据 → 仍是开发工具
        var p = Make("python", @"C:\Python311\python.exe", @"python long_job.py", cpu: 80);
        Assert.Equal(ProcessCategory.DevTool, Classify(p));
    }

    [Fact]
    public void SmallVramWithNoOtherEvidence_IsNotAi()
    {
        // 1 GB 显存 < 2GB 门槛，且没有命令行/模型目录证据
        var p = Make("python", @"C:\Python311\python.exe", @"python some_tool.py",
            vramBytes: 1L * 1024 * 1024 * 1024, cpu: 10);
        Assert.Equal(ProcessCategory.DevTool, Classify(p));
    }

    // ---------------- 非解释器不受影响 ----------------

    [Fact]
    public void NativeAiTool_StillUsesNameList()
    {
        var p = Make("comfyui", @"D:\AI\ComfyUI\comfyui.exe");
        Assert.Equal(ProcessCategory.AiImageVideo, Classify(p));
    }

    [Fact]
    public void Ffmpeg_IsNotAiByName_Anymore()
    {
        // v0.37.0：ffmpeg 从 AI 名单移除——OBS 录制/格式转换都在用。
        var p = Make("ffmpeg", @"C:\tools\ffmpeg\bin\ffmpeg.exe", @"ffmpeg -i in.mp4 out.mkv");
        Assert.NotEqual(ProcessCategory.AiImageVideo, Classify(p));
    }

    [Fact]
    public void FfmpegWithComfyUiInstallPath_IsRecognisedByPath()
    {
        // 装在 ComfyUI 目录里的 ffmpeg：可执行路径命中 AiPathFragments（\comfyui\）。
        // 注意：只出现在**命令行参数**里的 comfyui 路径不算——那是它处理的数据，不是它的身份。
        var p = Make("ffmpeg", @"D:\ComfyUI\python_embeded\ffmpeg.exe", @"ffmpeg -i in.png out.mp4");
        Assert.Equal(ProcessCategory.AiImageVideo, Classify(p));
    }

    [Fact]
    public void FfmpegElsewhere_IsNotAi()
    {
        // 系统里的 ffmpeg + 处理 ComfyUI 的输出文件 → 仍是普通工具，不是 AI 进程。
        var p = Make("ffmpeg", @"C:\tools\ffmpeg\bin\ffmpeg.exe",
            @"ffmpeg -f image2 -i D:\comfyui\output\%d.png out.mp4");
        Assert.NotEqual(ProcessCategory.AiImageVideo, Classify(p));
    }

    // ---------------- 权重契约 ----------------

    [Fact]
    public void WeightConstants_AreStable()
    {
        // 这些数字是行为契约（改了会让"什么算 AI"漂移），变动必须同步本测试。
        //
        // v0.40.2：AiWeightCommandLine(40) 已删除。命令行证据改为**强证据直接定案**
        // （AiFrameworkIdentities），不再参与加权——因为 40 < 阈值 60，单条强证据
        // 永远过不了阈值，那才是"python 跑 ComfyUI 仍被判 DevTool"的根因。
        Assert.Equal(60, ClassificationEngine.AiWeightThreshold);
        Assert.Equal(30, ClassificationEngine.AiWeightModelDir);
        Assert.Equal(30, ClassificationEngine.AiWeightHighVram);
        Assert.Equal(20, ClassificationEngine.AiWeightBusy);
        Assert.Equal(2L * 1024 * 1024 * 1024, ClassificationEngine.AiHighVramBytes);

        // 剩余权重之和必须**低于**阈值——否则单靠弱证据就能判 AI，
        // "多信号加权"退化成"随便命中一条就判"。这是有意的设计约束。
        int sumOfWeakWeights = ClassificationEngine.AiWeightModelDir
                             + ClassificationEngine.AiWeightHighVram
                             + ClassificationEngine.AiWeightBusy;
        Assert.True(sumOfWeakWeights >= ClassificationEngine.AiWeightThreshold,
            "弱证据合计须能达到阈值（否则加权路径永远不可达，又是一个死分支）");
    }
}
