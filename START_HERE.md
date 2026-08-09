# 从这里开始

这是 TestTracking 内网 AI/工程师交接入口。

1. 阅读 `README.md`，确认产品目标和正式系统边界。
2. 阅读 `docs/ARCHITECTURE.md`，理解模块和同步数据流。
3. 阅读 `docs/AI_HANDOFF.md`，确认不可破坏的安全与领域约束。
4. 阅读 `docs/BACKLOG.md`，从 P0 试点事项开始，不要直接扩展 P2 功能。
5. 使用开发演示模式启动页面，再运行 Release 构建和普通测试。
6. 只有获得专用空库连接串后，才运行 SQL Server 集成测试。
7. 只有获得公司 TFS、AD、IIS 环境后，才执行生产联调；不得伪造联调结果。

## 交付物定位

- 本仓库：唯一正式生产代码来源。
- `docs/`：架构、部署、AI 交接和后续待办。
- `scripts/package-handoff.sh`：生成离线交付包。
- 独立静态演示站：仅作 UI 参考，不能合并其模拟数据逻辑到正式系统。

## 首次检查

```bash
git status --short
dotnet build TestTracking.sln -c Release
dotnet test TestTracking.sln -c Release --no-build
```

修改前先复现问题或补测试；修改后记录实际运行过的验证，以及因缺少外部环境而未运行的项目。
