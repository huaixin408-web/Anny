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
    public async Task Probe_reads_connection_data_from_collection_root()
    {
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/_apis/connectionData", StringComparison.Ordinal))
            {
                return Json(new { serverVersion = "Azure DevOps Server 2022" });
            }

            return Json(new { value = Array.Empty<object>() });
        });
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "configured-project", null));

        await sut.ProbeCapabilities();

        var connection = Assert.Single(requests.Requests.Where(request => request.RequestUri!.AbsolutePath.EndsWith("connectionData", StringComparison.Ordinal)));
        Assert.Equal("/collection/_apis/connectionData", connection.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Repeated_wiql_continuation_token_stops_with_protocol_error()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var requests = new CapturingHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal)
            ? Json(new { workItems = Array.Empty<object>(), continuationToken = "repeat" })
            : Json(new { value = Array.Empty<object>() }));
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        await Assert.ThrowsAsync<TfsProtocolException>(() => sut.QueryStoriesAsync([new TfsScope(collection, project, "Area", "Iteration")]));

        Assert.Equal(2, requests.Requests.Count(request => request.RequestUri!.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Probe_configuration_checks_each_scope_project_and_plan()
    {
        var collection = Guid.NewGuid();
        var firstProject = Guid.NewGuid();
        var secondProject = Guid.NewGuid();
        var firstPlan = new TfsTestPlanSelection(1, collection, firstProject);
        var secondPlan = new TfsTestPlanSelection(2, collection, firstProject);
        var scopes = new[]
        {
            new TfsScope(collection, firstProject, "Area", "Iteration"),
            new TfsScope(collection, secondProject, "Area", "Iteration"),
        };
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/_apis/connectionData", StringComparison.Ordinal))
            {
                return Json(new { serverVersion = "Azure DevOps Server 2022" });
            }

            if (request.RequestUri.AbsolutePath.Contains($"/{secondProject}/_apis/wit/wiql", StringComparison.Ordinal))
            {
                return Json(new { workItems = new[] { new { id = 7 } } });
            }

            if (request.RequestUri.AbsolutePath.Contains($"/{secondProject}/_apis/wit/workitems/7", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/_apis/test/plans/2", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.RequestUri.AbsolutePath.Contains("/_apis/wit/wiql", StringComparison.Ordinal))
            {
                return Json(new { workItems = Array.Empty<object>() });
            }

            return Json(new { value = Array.Empty<object>() });
        });
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "configured-project", null));
        var configuration = new TfsSyncConfiguration(Guid.NewGuid(), scopes, [firstPlan, secondPlan]);

        var capabilities = await sut.ProbeCapabilities(configuration);

        Assert.False(capabilities.IsSupported);
        Assert.Contains($"scope:{scopes[1].ScopeId}:work-items", capabilities.MissingItems);
        Assert.Contains("plan:2:test-plans", capabilities.MissingItems);
        Assert.All(capabilities.MissingItems, item => Assert.DoesNotContain("?", item, StringComparison.Ordinal));
        Assert.DoesNotContain(requests.Requests, request => request.RequestUri!.AbsolutePath.Contains("runs/0/results", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Probe_allows_empty_scope_and_plan_but_reports_iteration_failure_by_scope()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var firstScope = new TfsScope(collection, project, "Area", "Iteration\\First");
        var secondScope = new TfsScope(collection, project, "Area", "Iteration\\Second");
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/_apis/connectionData", StringComparison.Ordinal))
            {
                return Json(new { serverVersion = "Azure DevOps Server 2022" });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/Iterations/Iteration/Second", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            return Json(new { workItems = Array.Empty<object>(), value = Array.Empty<object>() });
        });
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "configured-project", null));

        var capabilities = await sut.ProbeCapabilities(new TfsSyncConfiguration(Guid.NewGuid(), [firstScope, secondScope], []));

        Assert.False(capabilities.IsSupported);
        Assert.Contains($"scope:{secondScope.ScopeId}:iterations", capabilities.MissingItems);
        Assert.DoesNotContain(requests.Requests, request => request.RequestUri!.AbsolutePath.Contains("workitems/", StringComparison.Ordinal));
        Assert.DoesNotContain(requests.Requests, request => request.RequestUri!.AbsolutePath.Contains("runs/", StringComparison.Ordinal));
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
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));
        var stories = await sut.QueryStoriesAsync(new[] { new TfsScope(collection, project, "Area", "Iteration") });

        Assert.Equal(2, stories.Count);
        Assert.Single(stories[0].DirectTestCaseLinks);
        Assert.Equal(21, stories[0].DirectTestCaseLinks[0].WorkItemId);
        Assert.Contains(requests.Requests, request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/_apis/wit/wiql", StringComparison.Ordinal));
        Assert.Contains(requests.Requests, request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/_apis/wit/workitemsbatch", StringComparison.Ordinal));
        Assert.Contains(requests.Bodies, body => body.Contains("\"$expand\":\"Relations\"", StringComparison.Ordinal));
        Assert.All(requests.Requests.Where(request => !request.RequestUri!.AbsolutePath.EndsWith("/_apis/wit/wiql", StringComparison.Ordinal) &&
                                                       !request.RequestUri.AbsolutePath.EndsWith("/_apis/wit/workitemsbatch", StringComparison.Ordinal)),
            request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task Work_item_batches_are_partitioned_by_project_when_ids_overlap()
    {
        var collection = Guid.NewGuid();
        var firstProject = Guid.NewGuid();
        var secondProject = Guid.NewGuid();
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal))
            {
                return Json(new { workItems = new[] { new { id = 42 } } });
            }
            return Json(new
            {
                value = new[]
                {
                    new { id = 42, fields = new Dictionary<string, object?> { ["System.Title"] = request.RequestUri.AbsolutePath.Contains(firstProject.ToString(), StringComparison.Ordinal) ? "First" : "Second" }, relations = Array.Empty<object>() }
                }
            });
        });
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        var stories = await sut.QueryStoriesAsync([
            new TfsScope(collection, firstProject, "Area", "Iteration"),
            new TfsScope(collection, secondProject, "Area", "Iteration"),
        ]);

        Assert.Equal(2, stories.Count);
        Assert.Equal(new[] { firstProject, secondProject }.OrderBy(value => value), stories.Select(value => value.Key.ProjectId).OrderBy(value => value));
        Assert.Equal(2, requests.Requests.Count(value => value.Method == HttpMethod.Post && value.RequestUri!.AbsolutePath.EndsWith("workitemsbatch", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Resolves_relation_project_token_instead_of_assuming_configured_project()
    {
        var collection = Guid.NewGuid();
        var sourceProject = Guid.NewGuid();
        var targetProject = Guid.NewGuid();
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal))
            {
                return Json(new { workItems = new[] { new { id = 10 } } });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/workitemsbatch", StringComparison.Ordinal))
            {
                return Json(new
                {
                    value = new[]
                    {
                        new
                        {
                            id = 10,
                            fields = new Dictionary<string, object?>
                            {
                                ["System.Title"] = "Story",
                                ["System.TeamProject"] = "B",
                            },
                            relations = new[]
                            {
                                new { rel = "System.LinkTypes.TestedBy", url = $"https://tfs.local/A/_apis/wit/workItems/20" },
                            },
                        },
                    },
                });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/_apis/projects/A", StringComparison.Ordinal))
            {
                return Json(new { id = targetProject });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "A", null));

        var stories = await sut.QueryStoriesAsync([new TfsScope(collection, sourceProject, "Area", "Iteration")]);

        Assert.Equal(targetProject, Assert.Single(Assert.Single(stories).DirectTestCaseLinks).ProjectId);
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
                var skip = Uri.UnescapeDataString(request.RequestUri.Query).Contains("$skip=2", StringComparison.Ordinal) ? 2 : 0;
                return skip == 0
                    ? Json(new { value = new object[] { new { id = 3 }, new { id = 4 } } })
                    : Json(new { value = new object[] { new { id = 5 } } });
            }

            if (Uri.UnescapeDataString(request.RequestUri.Query).Contains("$skip=2", StringComparison.Ordinal))
            {
                return Json(new { value = Array.Empty<object>() });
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
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null), listPageSize: 2);
        var results = await sut.GetTestResultsAsync(new TfsTestPlanSelection(3, collection, project));

        Assert.Single(results);
        Assert.Equal(TestOutcome.Passed, results[0].Outcome);
        Assert.Contains(requests.Requests, request => Uri.UnescapeDataString(request.RequestUri!.Query).Contains("$skip=2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revisions_use_skip_top_pages_and_iteration_root_is_stripped()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var requests = new CapturingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("revisions", StringComparison.OrdinalIgnoreCase))
            {
                var second = Uri.UnescapeDataString(request.RequestUri.Query).Contains("$skip=2", StringComparison.Ordinal);
                var values = second
                    ? new[] { new { rev = 3, fields = new Dictionary<string, object?> { ["System.State"] = "Done" } } }
                    : new[] { new { rev = 1, fields = new Dictionary<string, object?> { ["System.State"] = "New" } }, new { rev = 2, fields = new Dictionary<string, object?> { ["System.State"] = "Active" } } };
                return Json(new { value = values });
            }

            return Json(new { path = "Iteration\\2026", attributes = new { startDate = "2026-01-01", finishDate = "2026-03-31" } });
        });
        var options = new TfsConnectionOptions("https://tfs.local", "collection", "Project", null);
        var sut = new TfsReadClient(requests, options, listPageSize: 2);

        var revisions = await sut.GetStoryRevisionsAsync(TfsStableKey.Create(collection, project, 7));
        var dates = await sut.GetIterationDatesAsync(new TfsScope(collection, project, "Area", "Project\\Iteration\\2026"));

        Assert.Equal(3, revisions.Count);
        Assert.Contains(requests.Requests, request => Uri.UnescapeDataString(request.RequestUri!.Query).Contains("$skip=2", StringComparison.Ordinal));
        Assert.Equal(DateOnly.Parse("2026-01-01"), dates!.StartDate);
        Assert.DoesNotContain(requests.Requests.Select(request => request.RequestUri!.AbsolutePath), path => path.Contains("Iterations/Project/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Rejects_scalar_wiql_shape_instead_of_publishing_empty_scope()
    {
        var requests = new CapturingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/wiql", StringComparison.Ordinal)
                ? Json(new { workItems = 1 })
                : Json(new { value = Array.Empty<object>() }));
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        await Assert.ThrowsAsync<TfsProtocolException>(() => sut.QueryStoriesAsync([
            new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration")
        ]));
    }

    [Fact]
    public async Task Rejects_missing_results_value_shape_instead_of_treating_it_as_empty()
    {
        var requests = new CapturingHandler(request => request.RequestUri!.AbsolutePath.Contains("/runs", StringComparison.Ordinal)
            ? Json(new { value = 3 })
            : Json(new { value = Array.Empty<object>() }));
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        await Assert.ThrowsAsync<TfsProtocolException>(() => sut.GetTestResultsAsync(
            new TfsTestPlanSelection(1, Guid.NewGuid(), Guid.NewGuid())));
    }

    [Fact]
    public async Task Pagination_limit_raises_protocol_error_instead_of_silent_truncation()
    {
        var requests = new CapturingHandler(request => request.RequestUri!.AbsolutePath.Contains("revisions", StringComparison.OrdinalIgnoreCase)
            ? Json(new { value = new[] { new { rev = 1, fields = new Dictionary<string, object?>() } } })
            : Json(new { value = Array.Empty<object>() }));
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null), listPageSize: 1, maxPageCount: 1);

        await Assert.ThrowsAsync<TfsProtocolException>(() => sut.GetStoryRevisionsAsync(
            TfsStableKey.Create(Guid.NewGuid(), Guid.NewGuid(), 1)));
    }

    [Fact]
    public async Task Timeout_during_capability_probe_is_reported_as_sanitized_timeout()
    {
        var requests = new CapturingHandler(_ => throw new TaskCanceledException("simulated timeout"));
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        var result = await sut.ProbeCapabilities(new TfsSyncConfiguration(Guid.NewGuid(), [], []));

        Assert.False(result.IsSupported);
        Assert.Equal("CAPABILITY_TIMEOUT", result.ErrorCode);
        Assert.All(result.MissingItems, item => Assert.DoesNotContain("?", item, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Redirect_response_is_not_followed_to_a_write_endpoint()
    {
        var requests = new CapturingHandler(request => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
        {
            Headers = { Location = new Uri("https://tfs.local/collection/project/_apis/wit/workitems/1") },
        });
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        await Assert.ThrowsAsync<HttpRequestException>(() => sut.QueryStoriesAsync([
            new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration")
        ]));

        Assert.Single(requests.Requests);
    }

    [Fact]
    public async Task Request_content_is_disposed_after_transport_send()
    {
        var requests = new CapturingHandler(_ => Json(new { workItems = Array.Empty<object>() }));
        var sut = new TfsReadClient(requests, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        await sut.QueryStoriesAsync([new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration")]);

        var request = Assert.Single(requests.Requests);
        Assert.NotNull(request.Content);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => request.Content!.ReadAsStringAsync());
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.Content is not null)
            {
                Bodies.Add(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
            return Task.FromResult(responder(request));
        }
    }
}
