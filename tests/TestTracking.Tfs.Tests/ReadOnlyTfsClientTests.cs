using System.Net;
using System.Net.Http.Json;
using TestTracking.Domain;
using TestTracking.Tfs;

namespace TestTracking.Tfs.Tests;

public sealed class ReadOnlyTfsClientTests
{
    [Fact]
    public async Task Rejects_write_methods_before_handler_is_called()
    {
        var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var policy = new ReadOnlyRequestPolicy();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policy.SendAsync(client, HttpMethod.Post, new Uri("https://tfs.local/t/collection/_apis/wit/workitems/1"), null));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Builds_scope_query_with_and_inside_scope_and_or_between_scopes()
    {
        var builder = new TfsWiqlBuilder();
        var query = builder.BuildQuery(new[]
        {
            new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area\\Payments", "Iteration\\2026"),
            new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area\\Core", "Iteration\\2026")
        });

        Assert.Contains("[System.AreaPath] UNDER 'Area\\Payments'", query);
        Assert.Contains("[System.IterationPath] UNDER 'Iteration\\2026'", query);
        Assert.Contains(" OR ", query);
    }

    [Fact]
    public async Task Reads_paginated_work_items_and_filters_direct_test_links()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal))
            {
                return Json(new { workItems = new[] { new { id = 10 }, new { id = 11 } } });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("workitemsbatch", StringComparison.Ordinal))
            {
                return Json(new
                {
                    value = new object[]
                    {
                        new
                        {
                            id = 10,
                            fields = new Dictionary<string, object?> { ["System.Title"] = "Story" },
                            relations = new[]
                            {
                                new { rel = "System.LinkTypes.Related", url = "https://tfs.local/_apis/wit/workItems/20" },
                                new { rel = "System.LinkTypes.TestedBy", url = "https://tfs.local/_apis/wit/workItems/21" }
                            }
                        },
                        new { id = 11, fields = new Dictionary<string, object?>(), relations = Array.Empty<object>() }
                    }
                });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(requests);
        var sut = new TfsReadClient(http, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));
        var stories = await sut.QueryStoriesAsync(new[] { new TfsScope(collection, project, "Area", "Iteration") });

        Assert.Equal(2, stories.Count);
        Assert.Single(stories[0].DirectTestCaseLinks);
        Assert.Equal(21, stories[0].DirectTestCaseLinks[0].WorkItemId);
        Assert.Contains(requests.Requests, request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/_apis/wit/wiql", StringComparison.Ordinal));
        Assert.Contains(requests.Requests, request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/_apis/wit/workitemsbatch", StringComparison.Ordinal));
        Assert.All(requests.Requests.Where(request => !request.RequestUri!.AbsolutePath.EndsWith("/_apis/wit/wiql", StringComparison.Ordinal) &&
                                                       !request.RequestUri.AbsolutePath.EndsWith("/_apis/wit/workitemsbatch", StringComparison.Ordinal)),
            request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task Maps_completed_results_and_continuation_token()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("runs", StringComparison.Ordinal) &&
                !request.RequestUri.AbsolutePath.Contains("results", StringComparison.Ordinal))
            {
                return Json(new { value = new[] { new { id = 3 } }, count = 1, continuationToken = "next" });
            }

            return Json(new
            {
                value = new object[]
                {
                    new { id = 4, testCase = new { id = "42" }, outcome = "Passed", state = "Completed", completedDate = "2026-08-07T00:00:00Z" },
                    new { id = 5, testCase = new { id = "43" }, outcome = "Failed", state = "InProgress", completedDate = (string?)null }
                }
            });
        });
        using var http = new HttpClient(requests);
        var sut = new TfsReadClient(http, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));
        var results = await sut.GetTestResultsAsync(new TfsTestPlanSelection(3, collection, project));

        Assert.Single(results);
        Assert.Equal(TestOutcome.Passed, results[0].Outcome);
        Assert.Contains(requests.Requests, request => request.RequestUri!.Query.Contains("continuationToken=next", StringComparison.Ordinal));
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }
}
