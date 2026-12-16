"""MemPilot 租约 API 一键演示 / 自检（零依赖，只用标准库）。

和 lease-example.py 的区别：那个是"接进你自己脚本"的模板（要手动填 token），
这个是"装完就能跑"的验收脚本——自动读令牌与端口，走完整链路并逐项核对：

    python tools/lease-demo.py              # 申请 4GB（soft），持有 3 秒，归还
    python tools/lease-demo.py --gb 12 --policy hard
    python tools/lease-demo.py --stress     # 真的分配内存（默认只分配实测达成量的 1/3）

它会验证四件事：
  1. 令牌/端口/服务可达        → 不能连通时给出可执行的修法，而不是堆栈
  2. 返回的是实测达成量        → achievedAvailableGb / shortfallGb
  3. requesterPid 不处置自己   → 自身进程及其子树不在挂起列表里
  4. 归还是干净的              → hard 策略下挂起数 == 恢复数，且 state=released

退出码（v0.69.0，业务结果与清理结果分开）：
  0  = 正常完成，租约已归还、挂起进程恢复完整
  1  = API 不可达 / 申请失败
  2  = 找不到令牌（需先在设置里启用租约 API）
  3  = 发现缺陷：租约挂起了调用方自己
  4  = 清理失败（归还失败，或挂起进程恢复不完整）
  5  = 业务失败（例如 --stress 分配时 MemoryError）
  6  = 业务失败与清理失败同时发生（两者都会分别记录并打印）
"""
import argparse
import json
import os
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

DEFAULT_PORT = 52717

EXIT_OK = 0
EXIT_API = 1
EXIT_USAGE = 2
EXIT_SAFETY = 3
EXIT_CLEANUP = 4
EXIT_BUSINESS = 5
EXIT_BOTH = 6


def data_dir() -> Path:
    base = os.environ.get("APPDATA") or str(Path.home() / "AppData" / "Roaming")
    return Path(base) / "MemPilot"


def load_token() -> str:
    path = data_dir() / "lease-token.txt"
    if not path.exists():
        return ""
    return path.read_text(encoding="utf-8", errors="replace").strip()


def load_port(cli_port: int | None) -> int:
    if cli_port:
        return cli_port
    cfg = data_dir() / "config.json"
    try:
        raw = json.loads(cfg.read_text(encoding="utf-8"))
        # 配置落盘用 camelCase；兼容 PascalCase 以防历史版本
        for key in ("leaseApiPort", "LeaseApiPort"):
            if isinstance(raw.get(key), int) and raw[key] > 0:
                return raw[key]
    except Exception:
        pass
    return DEFAULT_PORT


def allocate_memory(target_bytes: int, block: int = 64 * 1024 * 1024, on_progress=None):
    """按块分配内存（可被测试替换为抛 MemoryError 的替身）。"""
    chunks = []
    held = 0
    while held < target_bytes:
        chunks.append(bytearray(block))
        held += block
        if on_progress:
            on_progress(held)
    return chunks


class Api:
    def __init__(self, base: str, token: str):
        self.base = base
        self.token = token

    def call(self, method: str, path: str, body: dict | None = None) -> tuple[int, dict]:
        data = json.dumps(body).encode() if body is not None else None
        req = urllib.request.Request(self.base + path, data=data, method=method)
        req.add_header("Authorization", f"Bearer {self.token}")
        if data:
            req.add_header("Content-Type", "application/json")
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                return resp.status, json.loads(resp.read().decode() or "{}")
        except urllib.error.HTTPError as e:
            try:
                return e.code, json.loads(e.read().decode() or "{}")
            except Exception:
                return e.code, {}
        except urllib.error.URLError as e:
            return 0, {"error": f"unreachable: {e.reason}"}
        except TimeoutError:
            return 0, {"error": "timeout"}


def die_hint(status: int, info: dict) -> None:
    """把失败翻译成"你该点哪里"，这是首装体验里最容易丢人的一步。"""
    if status == 0:
        print(f"\n连不上 MemPilot（{info.get('error')}）。三件事按顺序查：", file=sys.stderr)
        print("  1. MemPilot 正在运行吗（托盘有图标）？", file=sys.stderr)
        print("  2. 设置 →「租约 API」勾选启用了吗？", file=sys.stderr)
        print("  3. 端口与设置页显示的一致吗？可用 --port 覆盖。", file=sys.stderr)
    elif status == 401:
        print("\n令牌不对。打开 MemPilot 设置页 →「租约 API」，点「重新生成」后重跑"
              "（令牌在 %APPDATA%\\MemPilot\\lease-token.txt）。", file=sys.stderr)
    elif status == 409:
        print(f"\n已有活跃租约：{info.get('holder') or info}。它归还或 TTL 到期后再试。", file=sys.stderr)
    else:
        print(f"\n请求失败：{status} {info}", file=sys.stderr)


def _release_lease(api: Api, lease_id: str, suspended: list) -> tuple[str | None, dict]:
    """归还并核对恢复完整性。返回 (cleanup_error 或 None, released 响应)。"""
    try:
        status, released = api.call("DELETE", f"/api/lease/{lease_id}")
    except Exception as e:  # 替身/网络层直接抛异常也不能阻断结果记录
        return f"归还请求异常：{e}", {}
    if not isinstance(released, dict):
        return f"归还失败：HTTP {status} 响应格式异常", {}
    if status != 200 or released.get("state") != "released":
        return f"归还失败：HTTP {status} {released.get('error') or released}", released
    restored = [p for p in (released.get("suspended") or []) if p.get("restored")]
    if len(restored) != len(suspended):
        return f"恢复不完整：挂起 {len(suspended)}，恢复 {len(restored)}", released
    return None, released


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="MemPilot lease API demo / self-check")
    ap.add_argument("--gb", type=float, default=4.0, help="目标可用内存（GB），默认 4")
    ap.add_argument("--ttl", type=int, default=120, help="租约 TTL 秒，默认 120")
    ap.add_argument("--policy", choices=("soft", "hard"), default="soft")
    ap.add_argument("--port", type=int, help="覆盖端口（默认读配置/52717）")
    ap.add_argument("--requester", default="lease-demo", help="调用方标识，写入决策日志")
    ap.add_argument("--stress", action="store_true",
                    help="真的分配内存（默认只报告，不压机器；可能触发 MemoryError）")
    args = ap.parse_args(argv)

    token = load_token()
    if not token:
        print("找不到租约令牌。先在 MemPilot 设置 →「租约 API」启用并显示令牌。", file=sys.stderr)
        return EXIT_USAGE

    port = load_port(args.port)
    api = Api(f"http://127.0.0.1:{port}", token)

    status, info = api.call("GET", "/api/status")
    if status != 200:
        die_hint(status, info)
        return EXIT_API
    print(f"MemPilot {info.get('version', '?')} · 可用 {info['availableGb']} / {info['totalGb']} GB"
          f" · 提交余量 {info.get('commitFreePct', '?')}%")

    status, lease = api.call("POST", "/api/lease", {
        "targetAvailableGb": args.gb,
        "ttlSeconds": args.ttl,
        "requester": args.requester,
        "policy": args.policy,
        "requesterPid": os.getpid(),     # 自己和子进程永不被处置（v0.23.0）
    })
    if status != 200:
        die_hint(status, lease)
        return EXIT_API

    lease_id = lease["id"]
    achieved = lease.get("achievedAvailableGb", 0)
    shortfall = lease.get("shortfallGb", 0)
    suspended = lease.get("suspended") or []

    print(f"租约 {lease_id}（{lease.get('policy')}）· 实测 {achieved} GB / 目标 {args.gb} GB"
          f" · 缺口 {shortfall} GB")
    print(f"  腾内存明细：{lease.get('details', '')}")

    # 核对 1：挂起列表里绝不能有自己（requesterPid 硬不变式）
    me = os.getpid()
    safety_violation = any(p.get("pid") == me for p in suspended)
    if safety_violation:
        print(f"  ✗ 缺陷：租约挂起了调用方自己（pid={me}）", file=sys.stderr)
    else:
        print(f"  ✓ 调用方自身（pid={me}）不在处置范围 · 挂起 {len(suspended)} 个")

    business_error: str | None = None
    cleanup_error: str | None = None
    held = 0

    try:
        if safety_violation:
            pass
        elif args.stress:
            # 真的吃内存：按实测达成量的 1/3 分配，最多 2 GB——演示链路，不是压力测试
            target = int(min(achieved * 0.33, 2.0) * 1024 ** 3)
            try:
                chunks = allocate_memory(
                    target,
                    on_progress=lambda h: print(f"\r  持有 {h / 1024 ** 3:.2f} GB …", end="", flush=True),
                )
                held = len(chunks) * 64 * 1024 * 1024
                print()
            except MemoryError:
                business_error = "分配时 OOM（MemoryError）—— 达成量低于真实需求"
                print("\n  ✗ 业务失败：分配时 OOM —— 这正是租约要避免的情况（说明达成量低于真实需求）",
                      file=sys.stderr)
        else:
            print("  （未加 --stress：不实际分配内存，只验证协议）")
        time.sleep(3)
    finally:
        # 即使业务失败（例如 MemoryError）也必须尝试归还；清理结果单独记录。
        cleanup_error, released = _release_lease(api, lease_id, suspended)
        released_susp = released.get("suspended") if isinstance(released, dict) else None
        restored = [p for p in (released_susp or []) if p.get("restored")]
        if cleanup_error is None:
            print(f"  ✓ 归还状态 {released.get('state')} · 恢复 {len(restored)}/{len(suspended)} 个挂起进程")
        else:
            print(f"  ✗ 清理失败：{cleanup_error}", file=sys.stderr)
        if held:
            print(f"  演示期间持有 {held / 1024 ** 3:.2f} GB（已随进程释放）")

    task_ok = business_error is None
    cleanup_ok = cleanup_error is None
    print(f"  结果：任务={'ok' if task_ok else 'failed'} · 清理={'ok' if cleanup_ok else 'failed'}")
    if business_error is not None:
        print(f"  ✗ 业务失败：{business_error}", file=sys.stderr)
    if cleanup_error is not None:
        print(f"  ✗ 清理失败：{cleanup_error}", file=sys.stderr)

    if safety_violation:
        return EXIT_SAFETY
    if not task_ok and not cleanup_ok:
        return EXIT_BOTH
    if not task_ok:
        return EXIT_BUSINESS
    if not cleanup_ok:
        return EXIT_CLEANUP
    return EXIT_OK


if __name__ == "__main__":
    raise SystemExit(main())
