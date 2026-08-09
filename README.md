# TestTracking 测试团队任务看板

TestTracking 是面向公司内网测试团队的任务跟踪系统。它把 Azure DevOps Server/TFS 中的 User Story、Test Case、Test Result 与测试团队自行维护的补充任务汇总到同一看板，用于日常跟踪和周会 Review，同时保持 TFS 只读。

## 当前能力

- 团队总览：活跃、本周完成、阻塞、逾期、风险关注项、成员和项目分布。
- 周会模式：按成员查看进行中、本周完成、下周计划、阻塞和未排期任务。
- 补充任务：创建、编辑、软删除、管理员恢复、标签、计划、进度和阻塞原因。
- Story 扩展：网站侧负责人、标签和备注，不回写 TFS。
- TFS 同步：范围和 Test Plan 探测、只读分页读取、原子快照、失败保留旧数据、每日 02:00 同步和手动重试。
- 安全：Windows Authentication、AD 双组授权、CSRF、SQL Server `rowversion`、完整审计和凭据脱敏。

## 技术结构

- `TestTracking.Domain`：领域规则、状态、日期和 Test Case 聚合。
- `TestTracking.Application`：统一查询、仪表盘和命令服务。
- `TestTracking.Infrastructure`：EF Core、SQL Server、审计、快照和并发控制。
- `TestTracking.Tfs`：Azure DevOps Server 2020/2022 只读适配层。
- `TestTracking.Web`：ASP.NET Core 8 Razor Pages、站内 JSON API 和同步运行器。

详细设计见 [架构说明](docs/ARCHITECTURE.md)，后续接手请先读 [START_HERE](START_HERE.md) 和 [AI 交接说明](docs/AI_HANDOFF.md)。

## 本地演示

需要 .NET 8 SDK。开发配置默认使用内存演示数据，不连接 SQL Server、TFS 或 AD：

```bash
dotnet restore TestTracking.sln
dotnet run --project src/TestTracking.Web/TestTracking.Web.csproj
```

浏览器打开终端显示的本地地址。演示模式只验证页面和交互，不能作为生产联调结论。

## 构建与测试

```bash
dotnet build TestTracking.sln -c Release
dotnet test TestTracking.sln -c Release --no-build
```

真实 SQL Server 验证需要一个专用空数据库：

```bash
TESTTRACKING_SQLSERVER_CONNECTION='<connection-string>' scripts/test-sqlserver.sh
```

未设置连接串时 SQL Server 集成测试会明确显示 `SKIP`。

## 生产部署

生产运行需要 SQL Server、Windows Authentication、AD 访问组和管理员组，以及只读 TFS 服务身份。配置示例位于 `src/TestTracking.Web/appsettings.Production.example.json`，部署步骤见 [DEPLOYMENT.md](docs/DEPLOYMENT.md)。不得把密码、PAT 或真实连接串提交到仓库。

## 独立演示站

静态演示站是独立交付物，只用于视觉和交互参考，不连接 TFS、AD 或 SQL Server，也不是生产代码来源。正式功能始终以本仓库为准。
