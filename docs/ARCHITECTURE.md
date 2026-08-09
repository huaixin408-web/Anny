# 系统架构

## 目标与边界

TestTracking 在不改变研发团队 TFS 和物理看板流程的前提下，为测试团队提供统一任务视图。TFS 是只读事实来源；网站只保存测试团队补充任务和 Story 扩展字段。MVP 仅服务一个逻辑测试团队。

## 模块职责

| 模块 | 职责 |
| --- | --- |
| Domain | 任务状态、计划日期、阻塞、标签、周窗口、风险和用例结果聚合规则 |
| Application | 统一任务 DTO、筛选、仪表盘、周会分组和应用命令 |
| Infrastructure | EF Core 模型、SQL Server 迁移、审计、软删除、rowversion、快照存储和分布式租约 |
| Tfs | Azure DevOps Server 2020/2022 的只读能力探测、WIQL、Work Item、关系、Revision、Iteration、Run 和 Result 读取 |
| Web | Razor Pages、站内 JSON API、Windows Authentication、AD 授权、CSRF 和同步调度 |

依赖方向为 Web → Application/Infrastructure/Tfs，Infrastructure → Application/Domain，Application → Domain，Tfs → Domain。Domain 不依赖 EF、ASP.NET 或 TFS SDK。

## 同步数据流

1. 每日 02:00 Asia/Shanghai 或管理员手动重试生成 RunId，并绑定不可变 ConfigVersion。
2. SQL Server `sp_getapplock` 保证多 IIS worker 只有一个同步运行。
3. 适配器先探测每个范围和 Test Plan 的能力与权限，再执行只读查询。
4. Story、直接 Tests/Tested By 用例、配置 Test Plan 内结果、Revision 和 Iteration 日期写入 RunId 隔离的暂存区。
5. 所有读取和暂存成功后，在单事务中发布 current/previous 快照并完成运行记录。
6. 任一步失败不替换当前快照；页面显示脱敏错误、上次尝试和上次成功。

Story 移出配置范围后作为历史项保留。Story 用例总数来自全部直接关联唯一 Test Case；执行结果只来自配置 Test Plan。每个用例取完成时间最新、同时间 Result ID 最大的已完成结果。

## 统一任务视图

- TFS Story：快照中的原始字段、状态、Iteration、历史标记和用例汇总。
- Story 网站扩展：负责人、标签、说明和独立 rowversion。
- 本地任务：标题、负责人、状态、计划、进度、优先级、标签、关联 Story、阻塞原因、备注、软删除和 rowversion。

查询层批量读取并合并两类来源。TFS 状态必须显式映射；未映射 Story 显示“状态待处理”，但不进入指标。

## 安全与一致性

- 生产使用 Negotiate/Windows Authentication；普通页面要求访问组，管理页面同时要求访问组和管理员组。
- 所有修改接口启用 CSRF。Cookie、HTTPS 和 IIS 设置由部署环境强制。
- 写操作记录对象、前后值、稳定操作者、服务器时间和 Request ID；同步快照批量数据不进入人工审计。
- 审计记录只追加；本地任务硬删除被拦截并转为软删除。
- 数据库生成 rowversion；过期版本导致 409，调用方必须重新加载。

## 运行模式

- Development + `UseInMemoryDemo=true`：内存数据和测试认证，只用于本地演示。
- Production：SQL Server、Negotiate、AD 组策略和可选 TFS 同步；缺少必要配置时启动失败。
