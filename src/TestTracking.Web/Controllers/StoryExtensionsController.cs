using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TestTracking.Application.Commands;
using TestTracking.Web;

namespace TestTracking.Web.Controllers;

[ApiController]
[Route("api/story-extensions")]
[Authorize(Policy = AuthorizationPolicies.Member)]
public sealed class StoryExtensionsController : ControllerBase
{
    private readonly StoryExtensionCommandService _commands;

    public StoryExtensionsController(StoryExtensionCommandService commands)
    {
        _commands = commands;
    }

    [HttpPut("{collectionId:guid}/{projectId:guid}/{workItemId:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(
        Guid collectionId,
        Guid projectId,
        int workItemId,
        [FromBody] StoryExtensionBody body,
        CancellationToken cancellationToken)
    {
        var rowVersion = body.RowVersion ?? Request.Headers.IfMatch.FirstOrDefault()?.Trim('"');
        if (string.IsNullOrWhiteSpace(rowVersion))
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { [nameof(body.RowVersion)] = ["RowVersion is required."] }));
        }

        var result = await _commands.UpdateAsync(
            new StoryExtensionKey(collectionId, projectId, workItemId),
            new UpdateStoryExtensionRequest(rowVersion, body.TestOwnerId, body.Tags, body.Notes),
            cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            collectionId,
            projectId,
            workItemId,
            testOwnerId = result.TestOwnerId,
            tags = result.Tags,
            notes = result.Notes,
            rowVersion = Convert.ToBase64String(result.RowVersion),
        });
    }
}
