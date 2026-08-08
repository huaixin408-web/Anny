using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TestTracking.Application.Commands;
using TestTracking.Application.Queries;
using TestTracking.Web;

namespace TestTracking.Web.Controllers;

[ApiController]
[Route("api/tasks")]
[Authorize(Policy = AuthorizationPolicies.Member)]
public sealed class TasksController : ControllerBase
{
    private readonly IUnifiedTaskQuery _query;
    private readonly LocalTaskCommandService _commands;

    public TasksController(IUnifiedTaskQuery query, LocalTaskCommandService commands)
    {
        _query = query;
        _commands = commands;
    }

    [HttpGet]
    public async Task<ActionResult<TaskPage>> List(
        [FromQuery] DashboardFilter filter,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _query.ListAsync(filter, page, pageSize, cancellationToken: cancellationToken).ConfigureAwait(false));
    }

    [HttpGet("recycle-bin")]
    public async Task<ActionResult<IReadOnlyList<UnifiedTaskDto>>> RecycleBin(CancellationToken cancellationToken)
    {
        return Ok(await _query.GetRecycleBinAsync(cancellationToken).ConfigureAwait(false));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<ActionResult<UnifiedTaskDto>> Create([FromBody] CreateTaskBody body, CancellationToken cancellationToken)
    {
        if (body.Title is null)
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { [nameof(body.Title)] = ["Title is required."] }));
        }

        var linked = body.LinkedStory?.ToDomain();
        var result = await _commands.CreateAsync(new CreateLocalTaskRequest(
            body.Title,
            body.TestOwnerId,
            body.ProjectId,
            Tags: body.Tags,
            Notes: body.Notes,
            Priority: body.Priority,
            PlannedStart: body.PlannedStart,
            PlannedEnd: body.PlannedEnd,
            Percent: body.Percent,
            Status: body.Status,
            BlockReason: body.BlockReason,
            LinkedStory: linked), cancellationToken: cancellationToken).ConfigureAwait(false);
        return CreatedAtAction(nameof(List), new { id = result.Task.Id }, ApiModelMapper.ToDto(result));
    }

    [HttpPut("{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<ActionResult<UnifiedTaskDto>> Update(Guid id, [FromBody] UpdateTaskBody body, CancellationToken cancellationToken)
    {
        var rowVersion = body.RowVersion ?? Request.Headers.IfMatch.FirstOrDefault()?.Trim('"');
        if (string.IsNullOrWhiteSpace(rowVersion))
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { [nameof(body.RowVersion)] = ["RowVersion is required."] }));
        }

        var result = await _commands.UpdateAsync(id, new UpdateLocalTaskRequest(
            rowVersion,
            body.Title,
            body.TestOwnerId,
            body.ProjectId,
            body.Tags,
            body.Notes,
            body.Priority,
            body.PlannedStart,
            body.PlannedEnd,
            body.Percent,
            body.Status,
            body.BlockReason,
            body.ReusePreviousBlockReason,
            body.LinkedStory?.ToDomain(),
            body.UnlinkStory), cancellationToken).ConfigureAwait(false);
        return Ok(ApiModelMapper.ToDto(result));
    }

    [HttpDelete("{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, [FromBody] RowVersionBody body, CancellationToken cancellationToken)
    {
        var rowVersion = body.RowVersion ?? Request.Headers.IfMatch.FirstOrDefault()?.Trim('"');
        if (string.IsNullOrWhiteSpace(rowVersion))
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { [nameof(body.RowVersion)] = ["RowVersion is required."] }));
        }

        await _commands.SoftDeleteAsync(id, rowVersion, cancellationToken: cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    [HttpPost("{id:guid}/restore")]
    [Authorize(Policy = AuthorizationPolicies.Admin)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(Guid id, [FromBody] RowVersionBody body, CancellationToken cancellationToken)
    {
        var rowVersion = body.RowVersion ?? Request.Headers.IfMatch.FirstOrDefault()?.Trim('"');
        if (string.IsNullOrWhiteSpace(rowVersion))
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { [nameof(body.RowVersion)] = ["RowVersion is required."] }));
        }

        await _commands.RestoreAsync(id, rowVersion, cancellationToken: cancellationToken).ConfigureAwait(false);
        return NoContent();
    }
}
