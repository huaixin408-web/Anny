# TestTracking 内网部署与试点验收

## 1. 运行前提

- Windows Server 2019 或更高版本，安装 IIS、ASP.NET Core Hosting Bundle 8。
- SQL Server 2019 或更高版本，数据库排序规则按公司标准设置。
- HTTPS 证书、公司 AD 访问组和管理员组。
- 一个专用域服务账号作为 IIS Application Pool Identity。账号仅授予 Azure DevOps Server Work Item、Test Plan、Test Run 读取权限，并授予应用数据库所需权限。

不得把密码、PAT 或连接凭据写入源码、JSON 配置、数据库、日志或审计。推荐由应用池域身份使用 Windows Integrated Authentication 访问 SQL Server 和 TFS。若公司要求独立秘密存储，应由部署平台把秘密注入进程环境，不得提交到仓库。

## 2. 发布与 IIS

1. 发布：`dotnet publish src/TestTracking.Web/TestTracking.Web.csproj -c Release -o <publish-folder>`。
2. 新建无托管代码的独立应用池，Identity 设置为专用域服务账号。
3. 站点启用 Windows Authentication，禁用 Anonymous Authentication。
4. 只绑定 HTTPS；在反向代理或负载均衡器上同样强制 HTTPS。
5. Application Pool 设置：Start Mode 为 `AlwaysRunning`，Idle Time-out 为 `0`；站点 Application Preload Enabled 为 `True`。
6. 应用池同时运行多个 worker 时，同步依靠 SQL Server `sp_getapplock` 互斥；仍建议 MVP 使用单 worker，减少内存与排障复杂度。

## 3. 配置

从 `src/TestTracking.Web/appsettings.Production.example.json` 创建部署环境配置。生产值优先使用环境变量注入，例如：

- `ConnectionStrings__TestTracking`
- `Authorization__AccessGroup`
- `Authorization__AdminGroup`
- `TfsSync__BaseUrl`

访问组使用 AD 可识别的组名或 SID。管理员必须同时属于访问组和管理员组；任何组解析失败均拒绝访问。

`TfsSync.ConfigVersion` 在任何范围、Test Plan 或状态映射变化时必须生成新 GUID。`Scopes` 中 Area 与 Iteration 在同一项内为 AND，多项之间为 OR，并包含子节点。`StateMappings` 必须显式列出允许参与指标的 TFS 状态；未列出的 Story 仍显示，但标记为状态待处理。同步启用后，启动时会校验必填配置；每天 `02:00 Asia/Shanghai` 自动运行，管理员也可从管理页手动重试。

当前 MVP 的同步配置由部署配置管理，管理页提供真实健康状态与重试，不在线修改范围。这样可确保配置版本不可变且变更走公司部署审计。

## 4. 数据库

部署前执行迁移或由获授权的发布流水线执行迁移。应用运行账号不应拥有任意数据库管理权限。审计表不设置自动清理；备份、恢复、保留周期按公司 SQL Server 运维策略执行。

迁移应在发布流水线或临时获授权的运维身份下执行：

`dotnet ef database update --project src/TestTracking.Infrastructure --startup-project src/TestTracking.Web --configuration Release`

应用运行身份不需要迁移或建表权限。升级前备份数据库；回滚应用版本前先确认新迁移是否向后兼容，禁止直接删除生产表或审计数据。

如需运行真实 SQL 验证，设置只用于测试的空数据库连接串：

`TESTTRACKING_SQLSERVER_CONNECTION=<dedicated-empty-database>`

然后运行 `scripts/test-sqlserver.sh`。脚本会应用迁移并验证 rowversion、FK、事务、快照轮换与同步互斥。

## 5. 安全验收

- 非访问组用户返回 403；未认证用户触发 Negotiate，并返回 `WWW-Authenticate: Negotiate`。
- 管理员页面要求访问组和管理员组双重满足。
- 所有修改表单验证 CSRF；并发冲突提示刷新，不静默覆盖。
- TFS 服务账号执行写操作时必须由 TFS 拒绝。建议由管理员使用同一账号在隔离验收脚本或 TFS 权限测试页验证一次，并保存证据，不在本应用中加入写接口。
- 查看日志，确认没有连接串、凭据、PAT、原始 TFS 错误正文或用户敏感字段。

## 6. 试点退出条件

- 先接入一个项目，由 3-5 名测试成员试用一周。
- 连续 5 次计划同步成功。
- 抽样 Story、唯一 Test Case 与最新完成 Result 和 TFS 一致。
- 权限、CSRF、并发冲突、失败保留旧快照、软删除与管理员恢复均通过。
- 完整开完一次未打开 Excel 的周会。
- 试点成员确认没有阻断问题，再归档旧 Excel 为只读。

## 7. 发布后检查

- 请求 `/`、`/Tasks`、`/Meeting`、`/Admin` 和 `/css/site.css`，确认页面与静态资源正常。
- 检查应用启动日志、Windows Event Log 和 IIS 日志，不得出现连接串、PAT 或原始 TFS 错误正文。
- 手动运行一次同步，核对上次尝试、上次成功、配置版本和脱敏错误。
- 模拟 TFS 暂时不可用，确认旧快照仍可访问；恢复后再手动重试。
- 数据库恢复演练遵循公司 SQL Server 运维策略，本应用不提供自动清理审计或硬删除入口。
