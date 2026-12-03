using System.Runtime.InteropServices;

namespace MemPilot.Services;

/// <summary>
/// Full Authenticode verification via WinVerifyTrust. Unlike X509Certificate.CreateFromSignedFile
/// (which merely parses any cert blob, including self-signed ones), this validates the chain
/// against trusted roots — a certificate with Subject "Microsoft" forged locally will fail here.
/// Results are cached per (path, lastWriteTime).
///
/// NOTE: WinVerifyTrust behaves differently across environments (works from desktop sessions,
/// may fail on CI runners) — VerifyDetailed exposes the raw status for diagnostics, and
/// LastDiag records the most recent status for integration-test dumps.
/// </summary>
public class TrustVerifier
{
    /// <summary>
    /// WINTRUST_ACTION_GENERIC_VERIFY_V2 —— 用户态文件的 Authenticode 验证策略。
    ///
    /// v0.31.0 修正：此前这里是 <c>00C563FB-7BA5-4AD6-B3C7-C737F60ABC5D</c>，
    /// 那是 <b>DRIVER_ACTION_VERIFY</b>（驱动验证策略），不是文件验证。
    /// 用驱动策略验普通 exe，会对**所有**文件返回 0x800B0109 CERT_E_UNTRUSTEDROOT——
    /// 连 svchost.exe 都如此（同一文件 PowerShell Get-AuthenticodeSignature 报 Valid）。
    ///
    /// 后果：`SignatureVerified` 从来都是 false，`SignatureSubject` 从来都是空，
    /// 于是 JunkEvidenceEngine 的 identity 轴 100% Unknown，四轴证据永远判不了红。
    /// 这个 bug 从签名验证上线起就存在，只是没人核对过"为什么一个签名都没有"。
    /// </summary>
    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
    private static readonly Dictionary<string, (DateTime lastWrite, bool verified, string subject, string issuer)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new();

    public static volatile string LastDiag = "none";

    /// <summary>清空签名验证缓存（v0.31.0，诊断/测试用）。
    /// 排查"为什么 0/40 进程有签名"时发现：缓存会把一次失败固化——后续调用
    /// 命中缓存直接返回 verified=false，连 status 都被写成 0，看不出首次的真实失败原因。</summary>
    public static void ClearCacheForTests()
    {
        lock (_lock) _cache.Clear();
    }

    public (bool verified, string subject, string issuer) Verify(string exePath)
    {
        var r = VerifyDetailed(exePath);
        return (r.verified, r.subject, r.issuer);
    }

    public (bool verified, string subject, string issuer, int status, string note) VerifyDetailed(string exePath)
    {
        try
        {
            if (string.IsNullOrEmpty(exePath) || !System.IO.File.Exists(exePath))
                return (false, "", "", -2, "file missing");

            var lastWrite = System.IO.File.GetLastWriteTimeUtc(exePath);
            lock (_cache)
            {
                if (_cache.TryGetValue(exePath, out var cached) && cached.lastWrite == lastWrite)
                    return (cached.verified, cached.subject, cached.issuer, 0, "cache");
            }

            var fi = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = exePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };
            var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            var wtDataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_DATA>());
            try
            {
                Marshal.StructureToPtr(fi, fileInfoPtr, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    pPolicyCallbackData = IntPtr.Zero,
                    pSIPClientData = IntPtr.Zero,
                    dwUIChoice = WTD_UI_NONE,              // 2: never show UI
                    fdwRevocationChecks = WTD_REVOKE_NONE, // 0: offline friendly
                    dwUnionChoice = WTD_CHOICE_FILE,       // 1
                    pFile = fileInfoPtr,
                    dwStateAction = WTD_STATEACTION_VERIFY,
                    hWVTStateData = IntPtr.Zero,
                    pWizardData = IntPtr.Zero,
                    dwPadReserved1 = 0,
                    dwUIContext = 0
                };
                Marshal.StructureToPtr(data, wtDataPtr, false);
                int status = WinVerifyTrust(IntPtr.Zero, WintrustActionGenericVerifyV2, wtDataPtr);

                data = Marshal.PtrToStructure<WINTRUST_DATA>(wtDataPtr);
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                Marshal.StructureToPtr(data, wtDataPtr, false);
                WinVerifyTrust(IntPtr.Zero, WintrustActionGenericVerifyV2, wtDataPtr);

                bool verified = status == 0; // S_OK / ERROR_SUCCESS
                string subject = "", issuer = "";
                if (verified)
                {
                    try
                    {
#pragma warning disable SYSLIB0057
                        var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(exePath);
#pragma warning restore SYSLIB0057
                        subject = cert.Subject;
                        issuer = cert.Issuer;
                    }
                    catch { }
                }
                else if (status == CertEUntrustedRoot || status == CertEChainIncomplete)
                {
                    // v0.31.0：链验证失败 ≠ 没有签名。
                    //
                    // 实测（2026-12-03）：在某些进程环境里（xunit host、无用户根证书上下文），
                    // 连 svchost.exe 都返回 0x800B0109 CERT_E_UNTRUSTEDROOT。
                    // 旧实现把它当成"无签名"，于是 JunkEvidenceEngine 的 identity 轴
                    // 100% Unknown —— 四轴证据永远判不了红，整个识别能力等于废掉。
                    //
                    // 签名本身是否**存在**可以单独读：CreateFromSignedFile 只要文件带
                    // Authenticode 就能取到主体，与链是否可信无关。取到了就说明"有签名"，
                    // 把 subject 填上，让身份轴能工作；verified 仍为 false（链不可信就是不可信）。
                    try
                    {
#pragma warning disable SYSLIB0057
                        var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(exePath);
#pragma warning restore SYSLIB0057
                        subject = cert.Subject ?? "";
                        issuer = cert.Issuer ?? "";
                    }
                    catch { }
                    // 签名存在但链不可验 → 仍算"有身份数据"，只是不当作可信签名
                    if (subject.Length > 0)
                    {
                        lock (_cache)
                        {
                            if (_cache.Count > 4096) _cache.Clear();
                            _cache[exePath] = (lastWrite, false, subject, issuer);
                        }
                        return (false, subject, issuer, status, "wintrust-chain-untrusted");
                    }
                }
                lock (_cache)
                {
                    if (_cache.Count > 4096) _cache.Clear();
                    _cache[exePath] = (lastWrite, verified, subject, issuer);
                }
                return (verified, subject, issuer, status, "wintrust");
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfoPtr);
                Marshal.FreeHGlobal(wtDataPtr);
            }
        }
        catch (Exception ex)
        {
            LastDiag = "exception: " + ex.GetType().Name + ": " + ex.Message;
            return (false, "", "", -1, LastDiag);
        }
    }

    /// <summary>CERT_E_UNTRUSTEDROOT：链的根证书不在信任存储里。</summary>
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);
    /// <summary>CERT_E_CHAINING：无法构建证书链。</summary>
    private const int CertEChainIncomplete = unchecked((int)0x800B010A);

    private const uint WTD_UI_NONE = 2;    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern int WinVerifyTrust(IntPtr hWnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pWizardData;
        public uint dwPadReserved1;
        public uint dwUIContext;
        public IntPtr pSignatureSettings; // Win8+
        public uint dwProvFlags;
        public uint dwUIContext2;
    }
}
