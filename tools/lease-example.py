"""MemPilot 租约 API 调用示例（v0.94.0：使用 tools/mempilot_sdk.py）。

用法：先启动 MemPilot 并开启「设置 → 租约 API」；SDK 会自动从数据目录读取
`lease-token.txt` 与 `config.json` 的端口（也可用 MEMPILOT_LEASE_TOKEN /
MEMPILOT_LEASE_PORT / MEMPILOT_DATA_DIR 覆盖），然后：

    python tools/lease-example.py          # 申请 8GB、跑一个占位任务、归还

真实接入点：在你自己的 AI 脚本里，把 `with client.lease(...)` 包住任务——
MemPilot 会压缩"安全子集"（绝不碰工作/游戏/前台进程）并把实测达成量返回给你，
退出（包括异常）时自动归还租约并恢复挂起的进程。
"""
import time

from mempilot_sdk import MempilotClient, MempilotConflict, MempilotError


def main() -> None:
    client = MempilotClient()
    try:
        info = client.status()
    except MempilotError as e:
        print("MemPilot 不可达或令牌不对：", e)
        return
    print(f"当前可用 {info['availableGb']} / {info['totalGb']} GB；活跃租约：{info['leaseActive']}")

    try:
        with client.lease(gb=8, ttl=3600, requester="my-ai-task", task_id="example-task") as lease:
            if lease.get("achievedAvailableGb", 0) < 8:
                print(f"注意：目标 8GB 只凑到了 {lease.get('achievedAvailableGb')} GB（缺口 "
                      f"{lease.get('shortfallGb')} GB）——任务可能仍会内存吃紧。")
            lease_id = lease["id"]
            print(f"租约 {lease_id} 生效（{lease['policy']}）：可用 {lease['afterAvailableGb']} GB"
                  f"（申请前 {lease['beforeAvailableGb']} GB），挂起 {len(lease.get('suspended') or [])} 个进程")
            print("（这里跑你的 AI 任务……示例只睡 3 秒）")
            time.sleep(3)
        print("已归还租约。")
    except MempilotConflict as e:
        print("已有活跃租约或冲突：", e)
    except MempilotError as e:
        print("租约失败：", e)


if __name__ == "__main__":
    main()
