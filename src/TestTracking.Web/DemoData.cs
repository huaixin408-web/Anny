using TestTracking.Application.Queries;
using TestTracking.Domain;

namespace TestTracking.Web;

internal static class DemoData
{
    public static IReadOnlyList<UnifiedTaskRow> Create()
    {
        var project = Guid.Parse("2fe4582b-41d9-4b71-90a4-0463e46d1661");
        var collection = Guid.Parse("902319b2-95aa-4d4a-bb4a-4c0ad4b1dc19");
        var now = DateTimeOffset.UtcNow;
        return
        [
            new UnifiedTaskRow { Source = TaskSource.Tfs, StableId = $"{collection:D}:{project:D}:1042", Title = "会员续费支持组合支付", ProjectId = project, ProjectName = "会员平台", TestOwnerId = "demo-wang", TestOwnerName = "王敏", Status = WorkStatus.InProgress, PercentComplete = 60, PlannedStart = DateOnly.FromDateTime(DateTime.Today.AddDays(-3)), PlannedEnd = DateOnly.FromDateTime(DateTime.Today.AddDays(2)), LastHumanUpdatedAt = now.AddDays(-1), Tags = ["回归", "P1"], TfsTestSummary = new TfsTestSummaryDto(18, 14, 12, 2, 0, 4, 0.857m) },
            new UnifiedTaskRow { Source = TaskSource.Local, StableId = "1689ebc1-8cb4-4d42-8372-5dc74c62ddac", Title = "支付网关故障演练", ProjectId = project, ProjectName = "会员平台", TestOwnerId = "demo-li", TestOwnerName = "李然", Status = WorkStatus.Blocked, PercentComplete = 35, PlannedStart = DateOnly.FromDateTime(DateTime.Today.AddDays(-7)), PlannedEnd = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), LastHumanUpdatedAt = now.AddDays(-8), BlockReason = "测试环境回调证书尚未更新", Tags = ["故障演练"], RowVersion = [1] },
            new UnifiedTaskRow { Source = TaskSource.Local, StableId = "36f81c40-55f7-483d-b83f-c8a9eb093bcd", Title = "Android 端升级兼容性验证", ProjectId = project, ProjectName = "会员平台", TestOwnerId = "demo-chen", TestOwnerName = "陈洁", Status = WorkStatus.NotStarted, PercentComplete = 0, PlannedStart = DateOnly.FromDateTime(DateTime.Today.AddDays(5)), PlannedEnd = DateOnly.FromDateTime(DateTime.Today.AddDays(8)), LastHumanUpdatedAt = now.AddHours(-4), Tags = ["移动端"], RowVersion = [2] },
            new UnifiedTaskRow { Source = TaskSource.Tfs, StableId = $"{collection:D}:{project:D}:1088", Title = "历史订单导出权限控制", ProjectId = project, ProjectName = "会员平台", TestOwnerId = "demo-wang", TestOwnerName = "王敏", Status = WorkStatus.Completed, PercentComplete = 100, CompletedAt = now.AddDays(-2), PlannedStart = DateOnly.FromDateTime(DateTime.Today.AddDays(-6)), PlannedEnd = DateOnly.FromDateTime(DateTime.Today.AddDays(-2)), LastHumanUpdatedAt = now.AddDays(-2), TfsTestSummary = new TfsTestSummaryDto(9, 9, 9, 0, 0, 0, 1m) },
            new UnifiedTaskRow { Source = TaskSource.Tfs, StableId = $"{collection:D}:{project:D}:1096", Title = "优惠券状态迁移", ProjectId = project, ProjectName = "会员平台", IsStateUnmapped = true, LastHumanUpdatedAt = now.AddHours(-10), TfsTestSummary = TfsTestSummaryDto.Empty },
        ];
    }
}
