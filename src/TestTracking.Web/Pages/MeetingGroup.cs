using TestTracking.Application.Queries;
namespace TestTracking.Web.Pages;
public sealed record MeetingGroup(string Title, IReadOnlyList<UnifiedTaskDto> Tasks);
