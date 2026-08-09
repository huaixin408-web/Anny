# 内网 AI 开发交接说明

## 当前状态

正式系统已经具备领域模型、SQL Server 持久化、只读 TFS 同步、统一查询/API、Razor Pages 看板、周会模式、任务维护、权限、审计和定时同步骨架。开发演示模式可以直接查看示例数据。

代码级自动测试不能替代公司环境验收。当前仍需在真实 SQL Server、Azure DevOps Server/TFS、AD 和 IIS 环境执行 `BACKLOG.md` 中的 P0 项目。

管理页目前提供同步健康状态、最近运行和手动重试；同步范围、Test Plan 和状态映射仍由部署配置管理，尚未提供在线配置编辑。

## 推荐接手顺序

1. 在干净环境执行 Restore、Release Build 和普通测试，保存版本与输出。
2. 启动 Development 演示，检查 `/`、`/Tasks`、`/Meeting`、`/Admin` 和 `/css/site.css`。
3. 准备专用 SQL Server 空库，运行 `scripts/test-sqlserver.sh`。
4. 按 `docs/DEPLOYMENT.md` 建测试 IIS 站点和 AD 测试组。
5. 先配置一个 TFS 项目、一个或少量范围及 Test Plan，完成抽样核对。
6. 完成 P0 试点后，再选择 P1 产品化事项。

## 配置入口

- 开发演示：`src/TestTracking.Web/appsettings.Development.json`。
- 生产模板：`src/TestTracking.Web/appsettings.Production.example.json`。
- 推荐使用环境变量注入连接串和环境差异配置。
- `TfsSync.ConfigVersion` 在范围、Test Plan 或状态映射变化时必须更换 GUID。

生产环境不要复制示例域名、GUID 和连接串作为真实值。优先让 IIS 应用池域身份以 Windows Integrated Authentication 访问 SQL Server 和 TFS。

## 关键接口

- `GET /api/dashboard`：统一筛选后的指标、风险、成员、项目和明细。
- `GET /api/tasks`、`GET /api/tasks/recycle-bin`：任务列表和回收站。
- `POST/PUT/DELETE /api/tasks`：补充任务写操作，要求 CSRF；更新和删除要求 rowversion。
- `POST /api/tasks/{id}/restore`：仅管理员恢复。
- `PUT /api/story-extensions/{collectionId}/{projectId}/{workItemId}`：Story 网站扩展字段。

这些都是经 AD 认证的站内接口，不是对外公共 API。

## 领域规则速查

- 周口径：Asia/Shanghai，周一 00:00 至下周一 00:00。
- 活跃：待开始、进行中、阻塞。
- 逾期：计划结束日早于今天且未完成/取消。
- 长期未更新：进行中或阻塞且 7×24 小时没有人工业务字段变化。
- 完成强制 100%；重新打开恢复此前非完成进度。
- 计划开始/结束同时填写或同时为空，结束不得早于开始。
- 每次进入阻塞必须提供新原因或明确复用旧原因，离开阻塞归档原因。
- 本地任务最多 20 个标签，标题 200 字，说明/备注/阻塞原因 2000 字。

## 验证矩阵

| 修改范围 | 最低验证 |
| --- | --- |
| Domain | Domain tests |
| Application 查询/命令 | Domain + Application tests |
| EF、迁移、审计、并发 | Infrastructure tests；有连接串时加 SQL Server integration |
| TFS 适配/同步 | Tfs tests + Infrastructure tests |
| Web、认证、页面、CSS | Web tests + 浏览器冒烟 |
| 跨层或交付 | 完整 Release build + 完整普通测试 |

## 已知边界

- SQL Server 集成测试没有专用连接串时会跳过，必须在交接记录中显式标注。
- Azure DevOps Server 真实版本、权限和字段差异只能由内网环境验证。
- 静态演示站只有模拟数据和 UI，不得作为生产功能完成证据。
- MVP 不包含提醒、多团队、Excel 导入、工时/估算、审批、TFS 回写和手机专属界面。
