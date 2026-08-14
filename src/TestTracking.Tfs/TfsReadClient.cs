using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using TestTracking.Domain;

namespace TestTracking.Tfs;

public sealed class TfsReadClient : ITfsReadClient, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly TfsConnectionOptions _options;
    private readonly ReadOnlyRequestPolicy _policy;
    private readonly TfsWiqlBuilder _wiqlBuilder;
    private readonly ConcurrentDictionary<string, Guid> _projectIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _listPageSize;
    private readonly int _maxPageCount;

    public TfsReadClient(
        HttpMessageHandler handler,
        TfsConnectionOptions options,
        ReadOnlyRequestPolicy? policy = null,
        TfsWiqlBuilder? wiqlBuilder = null,
        int listPageSize = 200,
        int maxPageCount = 1000)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _httpClient = new HttpClient(handler, disposeHandler: false);
        _ownsHttpClient = true;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _policy = policy ?? new ReadOnlyRequestPolicy();
        _wiqlBuilder = wiqlBuilder ?? new TfsWiqlBuilder();
        if (listPageSize is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(listPageSize), "List page size must be between 1 and 200.");
        }
        _listPageSize = listPageSize;
        if (maxPageCount is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPageCount), "Maximum page count must be between 1 and 100000.");
        }
        _maxPageCount = maxPageCount;
    }

    private TfsReadClient(
        HttpClient httpClient,
        TfsConnectionOptions options,
        ReadOnlyRequestPolicy? policy,
        TfsWiqlBuilder? wiqlBuilder,
        int listPageSize,
        int maxPageCount)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsHttpClient = true;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _policy = policy ?? new ReadOnlyRequestPolicy();
        _wiqlBuilder = wiqlBuilder ?? new TfsWiqlBuilder();
        if (listPageSize is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(listPageSize), "List page size must be between 1 and 200.");
        }
        _listPageSize = listPageSize;
        if (maxPageCount is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPageCount), "Maximum page count must be between 1 and 100000.");
        }
        _maxPageCount = maxPageCount;
    }

    public static TfsReadClient Create(
        TfsConnectionOptions options,
        ReadOnlyRequestPolicy? policy = null,
        TfsWiqlBuilder? wiqlBuilder = null,
        int listPageSize = 200,
        int maxPageCount = 1000,
        NetworkCredential? credential = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (credential is not null)
        {
            handler.Credentials = credential;
            handler.UseDefaultCredentials = false;
        }
        else
        {
            handler.UseDefaultCredentials = true;
        }
        return new TfsReadClient(
            new HttpClient(handler, disposeHandler: true),
            options,
            policy,
            wiqlBuilder,
            listPageSize,
            maxPageCount);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    public Task<TfsCapabilities> ProbeCapabilitiesAsync(CancellationToken cancellationToken = default) => ProbeCapabilities(cancellationToken);
    public Task<TfsCapabilities> ProbeCapabilitiesAsync(TfsSyncConfiguration configuration, CancellationToken cancellationToken = default) => ProbeCapabilities(configuration, cancellationToken);
    public Task<IReadOnlyList<TfsStory>> QueryStoriesAsync(IReadOnlyCollection<TfsScope> scopes, CancellationToken cancellationToken = default) => QueryStories(scopes, cancellationToken);
    public Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisionsAsync(TfsStableKey storyKey, CancellationToken cancellationToken = default) => GetStoryRevisions(storyKey, cancellationToken);
    public Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCasesAsync(IReadOnlyCollection<TfsStableKey> storyKeys, CancellationToken cancellationToken = default) => GetLinkedTestCases(storyKeys, cancellationToken);
    public Task<IReadOnlyList<TfsTestResult>> GetTestResultsAsync(TfsTestPlanSelection plan, CancellationToken cancellationToken = default) => GetTestResults(plan, cancellationToken);
    public Task<TfsIterationDates?> GetIterationDatesAsync(TfsScope scope, CancellationToken cancellationToken = default) => GetIterationDates(scope, cancellationToken);

    public Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(TfsStableKey storyKey, CancellationToken cancellationToken = default) =>
        GetLinkedTestCases([storyKey], cancellationToken);

    public Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(Guid collectionId, Guid projectId, int workItemId, CancellationToken cancellationToken = default) =>
        GetStoryRevisions(TfsStableKey.Create(collectionId, projectId, workItemId), cancellationToken);

    public Task<IReadOnlyList<TfsTestResult>> GetTestResults(int planId, Guid collectionId, Guid projectId, CancellationToken cancellationToken = default) =>
        GetTestResults(new TfsTestPlanSelection(planId, collectionId, projectId), cancellationToken);

    public Task<TfsIterationDates?> GetIterationDates(Guid projectId, string iterationPath, CancellationToken cancellationToken = default) =>
        GetIterationDates(new TfsScope(Guid.NewGuid(), projectId, string.Empty, iterationPath), cancellationToken);

    public async Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default)
    {
        var missing = new List<string>();
        string? serverVersion = null;
        var workItems = false;
        var plans = false;
        var runs = false;
        try
        {
            using var connection = await SendGetAsync(
                CollectionRelative("_apis/connectionData?connectOptions=none&lastChangeId=-1&lastChangeId64=-1"),
                cancellationToken).ConfigureAwait(false);
            if (connection.IsSuccessStatusCode)
            {
                serverVersion = GetHeader(connection, "X-TFS-ProductVersion") ??
                                GetHeader(connection, "X-VSS-ServerVersion");
                if (string.IsNullOrWhiteSpace(serverVersion) && connection.Content is not null)
                {
                    using var document = await JsonDocument.ParseAsync(
                        await connection.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    serverVersion = TryGetString(document.RootElement, "serverVersion");
                }
            }
            else
            {
                missing.Add("connectionData");
            }

            using var workItem = await SendGetAsync(
                Relative("_apis/wit/workitems/1?api-version=" + _options.ApiVersion), cancellationToken)
                .ConfigureAwait(false);
            workItems = workItem.IsSuccessStatusCode;
            if (!workItems)
            {
                missing.Add("work-items");
            }

            using var runsResponse = await SendGetAsync(
                Relative("_apis/test/runs?planId=0&api-version=" + _options.ApiVersion), cancellationToken)
                .ConfigureAwait(false);
            runs = runsResponse.IsSuccessStatusCode;
            if (!runs)
            {
                missing.Add("test-runs");
            }

            // Test Plan APIs use the shared Server 2020/2022 route.
            using var plansResponse = await SendGetAsync(
                Relative("_apis/test/plans?api-version=" + _options.ApiVersion), cancellationToken)
                .ConfigureAwait(false);
            plans = plansResponse.IsSuccessStatusCode;
            if (!plans)
            {
                missing.Add("test-plans");
            }

            var versionIsSupported = IsSupportedServerVersion(serverVersion);
            if (!versionIsSupported)
            {
                missing.Add("server-version");
            }

            return new TfsCapabilities(
                missing.Count == 0,
                SanitizeVersion(serverVersion),
                workItems,
                plans,
                runs,
                true,
                missing);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_TIMEOUT", ["probe"]);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_PROBE_FAILED", ["probe"]);
        }
        catch (TfsProtocolException)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_PROTOCOL", ["probe"]);
        }
    }

    public async Task<TfsCapabilities> ProbeCapabilities(
        TfsSyncConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var missing = new List<string>();
        string? serverVersion = null;

        try
        {
            using var connection = await SendGetAsync(
                CollectionRelative("_apis/connectionData?connectOptions=none&lastChangeId=-1&lastChangeId64=-1"),
                cancellationToken).ConfigureAwait(false);
            if (connection.IsSuccessStatusCode)
            {
                serverVersion = GetHeader(connection, "X-TFS-ProductVersion") ??
                                GetHeader(connection, "X-VSS-ServerVersion");
                if (string.IsNullOrWhiteSpace(serverVersion))
                {
                    using var document = await ReadJsonAsync(connection, cancellationToken).ConfigureAwait(false);
                    serverVersion = TryGetString(document.RootElement, "serverVersion");
                }
            }
            else
            {
                missing.Add("connectionData");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_TIMEOUT", ["connectionData"]);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            missing.Add("connectionData");
        }
        catch (TfsProtocolException)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_PROTOCOL", ["connectionData"]);
        }

        if (!IsSupportedServerVersion(serverVersion))
        {
            missing.Add("server-version");
        }

        try
        {
            var workItemsAvailable = true;
            foreach (var scope in configuration.Scopes)
            {
            var scopePrefix = $"scope:{scope.ScopeId}";
            var wiqlIds = await ProbeWiqlIdsAsync(scope, $"{scopePrefix}:wiql", missing, cancellationToken).ConfigureAwait(false);
            if (wiqlIds is null)
            {
                workItemsAvailable = false;
            }
            else if (wiqlIds.Count > 0)
            {
                workItemsAvailable &= await ProbeEndpointAsync(
                    HttpMethod.Post,
                    Relative($"_apis/wit/workitemsbatch?api-version={_options.ApiVersion}", scope.ProjectId),
                    new Dictionary<string, object?> { ["ids"] = wiqlIds.Take(200).ToArray(), ["$expand"] = "Relations" },
                    $"{scopePrefix}:work-items-batch",
                    missing,
                    cancellationToken).ConfigureAwait(false);
                workItemsAvailable &= await ProbeEndpointAsync(
                    HttpMethod.Get,
                    Relative($"_apis/wit/workitems/{wiqlIds[0]}?api-version={_options.ApiVersion}", scope.ProjectId),
                    null,
                    $"{scopePrefix}:work-items",
                    missing,
                    cancellationToken).ConfigureAwait(false);
            }

            workItemsAvailable &= await ProbeEndpointAsync(
                HttpMethod.Get,
                BuildIterationProbeUri(scope),
                null,
                $"{scopePrefix}:iterations",
                missing,
                cancellationToken).ConfigureAwait(false);
            }

            var plansAvailable = true;
            var runsAvailable = true;
            foreach (var plan in configuration.TestPlans.Distinct())
            {
            var planPrefix = $"plan:{plan.PlanId}";
            plansAvailable &= await ProbeEndpointAsync(
                HttpMethod.Get,
                Relative($"_apis/test/plans/{plan.PlanId}?api-version={_options.ApiVersion}", plan.ProjectId),
                null,
                $"{planPrefix}:test-plans",
                missing,
                cancellationToken).ConfigureAwait(false);
            var runProbe = await ProbeRunAsync(plan, $"{planPrefix}:test-runs", missing, cancellationToken).ConfigureAwait(false);
            runsAvailable &= runProbe.Success;
            if (runProbe.RunId is not null)
            {
                runsAvailable &= await ProbeEndpointAsync(
                    HttpMethod.Get,
                    Relative($"_apis/test/runs/{runProbe.RunId.Value}/results?$top=1&api-version={_options.ApiVersion}", plan.ProjectId),
                    null,
                    $"{planPrefix}:test-results",
                    missing,
                    cancellationToken).ConfigureAwait(false);
            }
            }

            return new TfsCapabilities(
                missing.Count == 0,
                SanitizeVersion(serverVersion),
                workItemsAvailable,
                plansAvailable,
                runsAvailable,
                true,
                missing);
        }
        catch (TfsTimeoutException)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_TIMEOUT", ["probe"]);
        }
        catch (TfsProtocolException)
        {
            return TfsCapabilities.Unsupported("CAPABILITY_PROTOCOL", ["probe"]);
        }
    }

    public async Task<IReadOnlyList<TfsStory>> QueryStories(
        IReadOnlyCollection<TfsScope> scopes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        if (scopes.Count == 0)
        {
            return [];
        }

        var workItemIds = new Dictionary<(Guid CollectionId, Guid ProjectId, int Id), HashSet<Guid>>();
        foreach (var projectScopes in scopes.GroupBy(scope => (scope.CollectionId, scope.ProjectId)))
        {
            var query = _wiqlBuilder.BuildQuery(projectScopes);
            await foreach (var id in QueryWiqlIdsAsync(projectScopes.Key, query, cancellationToken))
            {
                workItemIds.TryAdd((projectScopes.Key.CollectionId, projectScopes.Key.ProjectId, id), []);
                foreach (var scope in projectScopes)
                {
                    workItemIds[(projectScopes.Key.CollectionId, projectScopes.Key.ProjectId, id)].Add(scope.ScopeId);
                }
            }
        }

        var stories = new List<TfsStory>();
        foreach (var projectIds in workItemIds.Keys.GroupBy(key => (key.CollectionId, key.ProjectId)))
        {
            foreach (var batch in projectIds.Chunk(200))
            {
                var response = await ReadWorkItemsBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                foreach (var item in response)
                {
                    var key = TfsStableKey.Create(item.CollectionId, item.ProjectId, item.Id);
                    var fields = item.Fields;
                    var sourceProjectName = GetString(fields, "System.TeamProject");
                    CacheSourceProjectName(sourceProjectName, key.ProjectId);
                    var relations = await ParseRelationsAsync(item.Relations, key.CollectionId, key.ProjectId, sourceProjectName, cancellationToken).ConfigureAwait(false);
                    var direct = relations
                        .Where(link => IsTestLink(link.Relation))
                        .Select(link => link.Target)
                        .Distinct()
                        .ToArray();
                    var scoped = workItemIds[(item.CollectionId, item.ProjectId, item.Id)];
                    var matched = scopes.Where(scope =>
                            scope.CollectionId == item.CollectionId && scope.ProjectId == item.ProjectId &&
                            IsUnder(GetString(fields, "System.AreaPath"), scope.AreaPath) &&
                            IsUnder(GetString(fields, "System.IterationPath"), scope.IterationPath))
                        .Select(scope => scope.ScopeId)
                        .ToHashSet();
                    if (matched.Count == 0)
                    {
                        matched = scoped;
                    }

                    stories.Add(new TfsStory(
                        key,
                        GetString(fields, "System.Title"),
                        GetString(fields, "System.State"),
                        GetDate(fields, "System.ChangedDate"),
                        fields,
                        relations,
                        direct,
                        matched));
                }
            }
        }

        return stories
            .GroupBy(story => story.Key)
            .Select(group => group.Aggregate(MergeStories))
            .OrderBy(story => story.Key.CollectionId)
            .ThenBy(story => story.Key.ProjectId)
            .ThenBy(story => story.Key.WorkItemId)
            .ToArray();
    }

    public async Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(
        TfsStableKey storyKey,
        CancellationToken cancellationToken = default)
    {
        var uri = Relative($"_apis/wit/workItems/{storyKey.WorkItemId}/revisions?api-version={_options.ApiVersion}", storyKey.ProjectId);
        var revisions = new List<TfsStoryRevision>();
        await foreach (var value in ReadPagedListValuesAsync(uri, cancellationToken))
        {
            var fields = ReadFields(value);
            revisions.Add(new TfsStoryRevision(
                GetInt(value, "rev"),
                GetString(fields, "System.State"),
                GetDate(fields, "System.ChangedDate"),
                fields));
        }

        return revisions;
    }

    public async Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(
        IReadOnlyCollection<TfsStableKey> storyKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storyKeys);
        var links = new List<TfsWorkItemLink>();
        foreach (var projectKeys in storyKeys.GroupBy(key => (key.CollectionId, key.ProjectId)))
        {
            foreach (var batch in projectKeys.Chunk(200))
            {
                var response = await ReadWorkItemsBatchAsync(batch.Select(key => (key.CollectionId, key.ProjectId, key.WorkItemId)), cancellationToken)
                    .ConfigureAwait(false);
                foreach (var item in response)
                {
                    var storyKey = TfsStableKey.Create(item.CollectionId, item.ProjectId, item.Id);
                    var sourceProjectName = GetString(item.Fields, "System.TeamProject");
                    CacheSourceProjectName(sourceProjectName, storyKey.ProjectId);
                    links.AddRange((await ParseRelationsAsync(item.Relations, storyKey.CollectionId, storyKey.ProjectId, sourceProjectName, cancellationToken).ConfigureAwait(false)).Where(link => IsTestLink(link.Relation)));
                }
            }
        }

        return links.Distinct().ToArray();
    }

    public async Task<IReadOnlyList<TfsTestResult>> GetTestResults(
        TfsTestPlanSelection plan,
        CancellationToken cancellationToken = default)
    {
        var runsUri = Relative($"_apis/test/runs?planId={plan.PlanId}&api-version={_options.ApiVersion}", plan.ProjectId);
        var results = new List<TfsTestResult>();
        await foreach (var run in ReadPagedListValuesAsync(runsUri, cancellationToken))
        {
            var runId = GetInt(run, "id");
            if (runId <= 0)
            {
                continue;
            }

            var resultUri = Relative($"_apis/test/runs/{runId}/results?api-version={_options.ApiVersion}", plan.ProjectId);
            await foreach (var result in ReadPagedListValuesAsync(resultUri, cancellationToken))
            {
                var outcome = MapOutcome(GetString(result, "outcome"));
                var state = GetString(result, "state");
                var completed = GetDate(result, "completedDate");
                if (!string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase) || completed is null)
                {
                    continue;
                }

                var testCaseId = GetInt(result, "testCase", "id");
                if (testCaseId <= 0)
                {
                    testCaseId = GetInt(result, "testCaseId");
                }

                if (testCaseId <= 0)
                {
                    continue;
                }

                results.Add(new TfsTestResult(
                    TfsStableKey.Create(plan.CollectionId, plan.ProjectId, testCaseId),
                    plan.PlanId,
                    GetLong(result, "id"),
                    outcome,
                    completed,
                    testCaseId));
            }
        }

        return results
            .GroupBy(value => (value.TestCaseKey, value.TestPlanId, value.ResultId))
            .Select(group => group.First())
            .ToArray();
    }

    public async Task<TfsIterationDates?> GetIterationDates(
        TfsScope scope,
        CancellationToken cancellationToken = default)
    {
        var rootlessPath = StripIterationProjectRoot(scope.IterationPath);
        var encodedPath = string.Join("/", rootlessPath.Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        var uri = Relative($"_apis/wit/classificationnodes/Iterations/{encodedPath}?api-version={_options.ApiVersion}", scope.ProjectId);
        using var response = await SendGetAsync(uri, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = RequireObject(document.RootElement, "iteration");
        var attributes = root.TryGetProperty("attributes", out var attr)
            ? RequireObject(attr, "iteration.attributes")
            : (JsonElement?)null;
        return new TfsIterationDates(
            GetString(root, "path") ?? scope.IterationPath,
            ParseDateOnly(attributes is null ? null : GetString(attributes.Value, "startDate")),
            ParseDateOnly(attributes is null ? null : GetString(attributes.Value, "finishDate")));
    }

    private async IAsyncEnumerable<int> QueryWiqlIdsAsync(
        (Guid CollectionId, Guid ProjectId) project,
        string query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? continuation = null;
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        var pageCount = 0;
        while (true)
        {
            if (++pageCount > _maxPageCount)
            {
                throw new TfsProtocolException("WIQL continuation exceeded the maximum page count.");
            }

            var suffix = continuation is null ? string.Empty : "&continuationToken=" + Uri.EscapeDataString(continuation);
            var uri = Relative("_apis/wit/wiql?api-version=" + _options.ApiVersion + suffix, project.ProjectId);
            using var response = await SendPostJsonAsync(uri, new { query }, cancellationToken).ConfigureAwait(false);
            await EnsureSuccessAsync(response).ConfigureAwait(false);
            using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var values = RequireArrayProperty(document.RootElement, "workItems", "WIQL");
            foreach (var value in values.EnumerateArray())
            {
                var id = GetInt(value, "id");
                if (id > 0)
                {
                    yield return id;
                }
            }

            continuation = GetString(document.RootElement, "continuationToken") ??
                           GetHeader(response, "x-ms-continuationtoken");
            if (string.IsNullOrWhiteSpace(continuation))
            {
                yield break;
            }

            if (!seenTokens.Add(continuation))
            {
                throw new TfsProtocolException("WIQL continuation token repeated.");
            }
        }
    }

    private async Task<IReadOnlyList<RawWorkItem>> ReadWorkItemsBatchAsync(
        IEnumerable<(Guid CollectionId, Guid ProjectId, int Id)> keys,
        CancellationToken cancellationToken)
    {
        var ids = keys.ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var project = ids[0].ProjectId;
        var uri = Relative("_apis/wit/workitemsbatch?api-version=" + _options.ApiVersion, project);
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ids"] = ids.Select(value => value.Id).Distinct().ToArray(),
            ["$expand"] = "Relations",
        };
        using var response = await SendPostJsonAsync(uri, payload, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var raw = new List<RawWorkItem>();
        foreach (var value in ReadArray(document.RootElement, "workitemsbatch"))
        {
            var id = GetInt(value, "id");
            if (id <= 0)
            {
                continue;
            }

            var key = ids.FirstOrDefault(item => item.Id == id);
            raw.Add(new RawWorkItem(
                key.CollectionId,
                key.ProjectId,
                id,
                ReadFields(value),
                value.TryGetProperty("relations", out var relation) ? relation.Clone() : default));
        }

        return raw;
    }

    private async IAsyncEnumerable<JsonElement> ReadPagedListValuesAsync(
        Uri firstUri,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var skip = 0;
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        var pageCount = 0;
        while (true)
        {
            if (++pageCount > _maxPageCount)
            {
                throw new TfsProtocolException($"TFS list endpoint exceeded the maximum page count ({_maxPageCount}).");
            }

            var pageUri = AddQuery(AddQuery(firstUri, "$skip", skip.ToString(CultureInfo.InvariantCulture)), "$top", _listPageSize.ToString(CultureInfo.InvariantCulture));
            using var response = await SendGetAsync(pageUri, cancellationToken).ConfigureAwait(false);
            await EnsureSuccessAsync(response).ConfigureAwait(false);
            using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var values = ReadArray(document.RootElement, firstUri.AbsolutePath);
            var fingerprint = string.Join('|', values.Select(value => value.GetRawText()));
            if (!fingerprints.Add(fingerprint))
            {
                throw new TfsProtocolException($"TFS list endpoint repeated page {pageCount}.");
            }

            foreach (var value in values)
            {
                yield return value.Clone();
            }

            if (values.Count < _listPageSize)
            {
                yield break;
            }

            skip += _listPageSize;
            if (pageCount >= _maxPageCount)
            {
                throw new TfsProtocolException($"TFS list endpoint exceeded the maximum page count ({_maxPageCount}).");
            }
        }
    }

    private async IAsyncEnumerable<JsonElement> ReadPagedValuesAsync(
        Uri firstUri,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var next = firstUri;
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        var pageCount = 0;
        do
        {
            if (++pageCount > _maxPageCount)
            {
                throw new TfsProtocolException($"TFS continuation endpoint exceeded the maximum page count ({_maxPageCount}).");
            }

            using var response = await SendGetAsync(next, cancellationToken).ConfigureAwait(false);
            await EnsureSuccessAsync(response).ConfigureAwait(false);
            using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var values = RequireArrayProperty(document.RootElement, "value", firstUri.AbsolutePath);
            foreach (var value in values.EnumerateArray())
            {
                yield return value.Clone();
            }

            var continuation = GetString(document.RootElement, "continuationToken") ??
                               GetHeader(response, "x-ms-continuationtoken");
            if (string.IsNullOrWhiteSpace(continuation))
            {
                next = null!;
            }
            else if (!seenTokens.Add(continuation))
            {
                throw new TfsProtocolException("TFS continuation token repeated.");
            }
            else
            {
                next = AddQuery(firstUri, "continuationToken", continuation);
            }
        }
        while (next is not null);
    }

    private Task<HttpResponseMessage> SendGetAsync(Uri uri, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, uri, null, cancellationToken);

    private Task<HttpResponseMessage> SendPostJsonAsync(Uri uri, object payload, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, uri, JsonContent.Create(payload), cancellationToken);

    private async Task<bool> ProbeEndpointAsync(
        HttpMethod method,
        Uri uri,
        object? payload,
        string missingKey,
        ICollection<string> missing,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = method == HttpMethod.Get
                ? await SendGetAsync(uri, cancellationToken).ConfigureAwait(false)
                : await SendPostJsonAsync(uri, payload ?? new { }, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }
        }
        catch (HttpRequestException)
        {
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TfsTimeoutException();
        }

        missing.Add(missingKey);
        return false;
    }

    private async Task<IReadOnlyList<int>?> ProbeWiqlIdsAsync(
        TfsScope scope,
        string missingKey,
        ICollection<string> missing,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendPostJsonAsync(
                Relative($"_apis/wit/wiql?api-version={_options.ApiVersion}", scope.ProjectId),
                new { query = "SELECT [System.Id] FROM WorkItems WHERE [System.Id] > 0" },
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                missing.Add(missingKey);
                return null;
            }

            using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var values = RequireArrayProperty(document.RootElement, "workItems", "WIQL capability probe");

            return values.EnumerateArray()
                .Select(value => GetInt(value, "id"))
                .Where(value => value > 0)
                .Take(200)
                .ToArray();
        }
        catch (HttpRequestException)
        {
        }
        catch (JsonException)
        {
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TfsTimeoutException();
        }

        missing.Add(missingKey);
        return null;
    }

    private async Task<(bool Success, int? RunId)> ProbeRunAsync(
        TfsTestPlanSelection plan,
        string missingKey,
        ICollection<string> missing,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendGetAsync(
                Relative($"_apis/test/runs?planId={plan.PlanId}&$top=1&api-version={_options.ApiVersion}", plan.ProjectId),
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                missing.Add(missingKey);
                return (false, null);
            }

            using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var values = ReadArray(document.RootElement, "test-runs capability probe");
            var runId = values
                .Select(value => GetInt(value, "id"))
                .FirstOrDefault(value => value > 0);
            return (true, runId > 0 ? runId : null);
        }
        catch (HttpRequestException)
        {
        }
        catch (JsonException)
        {
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TfsTimeoutException();
        }

        missing.Add(missingKey);
        return (false, null);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        Uri uri,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        _policy.EnsureAllowed(request);
        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private Uri Relative(string path, Guid? projectId = null)
    {
        var collection = Uri.EscapeDataString(_options.Collection);
        var project = projectId is null || projectId == Guid.Empty
            ? Uri.EscapeDataString(_options.Project)
            : projectId.Value.ToString();
        var relative = $"{collection}/{project}/{path.TrimStart('/')}";
        return new Uri(_options.BaseUri, relative);
    }

    private Uri CollectionRelative(string path)
    {
        var collection = Uri.EscapeDataString(_options.Collection);
        return new Uri(_options.BaseUri, $"{collection}/{path.TrimStart('/')}");
    }

    private string StripIterationProjectRoot(string path)
    {
        var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 1 && segments[0].Equals(_options.Project, StringComparison.OrdinalIgnoreCase))
        {
            return string.Join('\\', segments.Skip(1));
        }

        return path;
    }

    private Uri BuildIterationProbeUri(TfsScope scope)
    {
        var rootlessPath = StripIterationProjectRoot(scope.IterationPath);
        var encodedPath = string.Join("/", rootlessPath.Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        var suffix = string.IsNullOrWhiteSpace(encodedPath) ? string.Empty : "/" + encodedPath;
        return Relative($"_apis/wit/classificationnodes/Iterations{suffix}?api-version={_options.ApiVersion}", scope.ProjectId);
    }

    private static Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return Task.CompletedTask;
        }

        throw new HttpRequestException($"TFS request failed ({(int)response.StatusCode} {response.StatusCode}).");
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static JsonElement RequireObject(JsonElement root, string endpoint)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new TfsProtocolException($"TFS {endpoint} response root must be an object.");
        }

        return root;
    }

    private static JsonElement RequireArrayProperty(JsonElement root, string property, string endpoint)
    {
        RequireObject(root, endpoint);
        if (!root.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array)
        {
            throw new TfsProtocolException($"TFS {endpoint} response must contain array '{property}'.");
        }

        return values;
    }

    private static IReadOnlyList<JsonElement> ReadArray(JsonElement root, string endpoint)
    {
        var values = RequireArrayProperty(root, "value", endpoint);
        return values.EnumerateArray().Select(value => value.Clone()).ToArray();
    }

    private static IReadOnlyDictionary<string, object?> ReadFields(JsonElement value)
    {
        RequireObject(value, "work item");
        if (!value.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
        {
            throw new TfsProtocolException("TFS work item must contain object 'fields'.");
        }

        return fields.EnumerateObject().ToDictionary(property => property.Name, property => ToObject(property.Value), StringComparer.OrdinalIgnoreCase);
    }

    private static object? ToObject(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDecimal(out var decimalValue) => decimalValue,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => value.Clone(),
    };

    private async Task<IReadOnlyList<TfsWorkItemLink>> ParseRelationsAsync(
        JsonElement relations,
        Guid collectionId,
        Guid sourceProjectId,
        string? sourceProjectName,
        CancellationToken cancellationToken)
    {
        if (relations.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<TfsWorkItemLink>();
        foreach (var relation in relations.EnumerateArray())
        {
            var rel = GetString(relation, "rel");
            var url = GetString(relation, "url");
            if (string.IsNullOrWhiteSpace(rel) || string.IsNullOrWhiteSpace(url) || !TryGetWorkItemId(url, out var id))
            {
                continue;
            }

            var targetProjectId = await ResolveRelationProjectIdAsync(url, collectionId, sourceProjectId, sourceProjectName, cancellationToken).ConfigureAwait(false);
            if (targetProjectId == Guid.Empty)
            {
                continue;
            }

            result.Add(new TfsWorkItemLink(rel, TfsStableKey.Create(collectionId, targetProjectId, id)));
        }

        return result;
    }

    private async Task<Guid> ResolveRelationProjectIdAsync(
        string url,
        Guid collectionId,
        Guid sourceProjectId,
        string? sourceProjectName,
        CancellationToken cancellationToken)
    {
        if (!TryGetRelationProjectToken(url, out var token) || token.Length == 0)
        {
            return sourceProjectId;
        }

        if (Guid.TryParse(token, out var projectId))
        {
            return projectId;
        }

        if (!string.IsNullOrWhiteSpace(sourceProjectName) &&
            string.Equals(token, sourceProjectName, StringComparison.OrdinalIgnoreCase))
        {
            return sourceProjectId;
        }

        if (_projectIds.TryGetValue(token, out var cached) && cached != Guid.Empty)
        {
            return cached;
        }

        using var response = await SendGetAsync(CollectionRelative($"_apis/projects/{Uri.EscapeDataString(token)}?api-version={_options.ApiVersion}"), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return Guid.Empty;
        }

        using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var value = TryGetString(document.RootElement, "id");
        if (!Guid.TryParse(value, out var resolved))
        {
            return Guid.Empty;
        }

        _projectIds[token] = resolved;
        return resolved;
    }

    private void CacheSourceProjectName(string? projectName, Guid projectId)
    {
        if (!string.IsNullOrWhiteSpace(projectName) && projectId != Guid.Empty)
        {
            _projectIds.TryAdd(projectName, projectId);
        }
    }

    private static bool TryGetRelationProjectToken(string url, out string token)
    {
        token = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var apiIndex = Array.FindIndex(segments, value => value.Equals("_apis", StringComparison.OrdinalIgnoreCase));
        if (apiIndex <= 0)
        {
            return false;
        }

        token = Uri.UnescapeDataString(segments[apiIndex - 1]);
        return true;
    }

    private static bool IsTestLink(string relation)
    {
        var normalized = relation.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return System.Text.RegularExpressions.Regex.IsMatch(normalized, @"(?:^|[./])tests(?:-|$)") ||
               System.Text.RegularExpressions.Regex.IsMatch(normalized, @"(?:^|[./])testedby(?:-|$)");
    }

    private static bool IsUnder(string? actual, string expected)
    {
        if (string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        return actual.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
               actual.StartsWith(expected.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static TfsStory MergeStories(TfsStory first, TfsStory second) => first with
    {
        ScopeIds = first.ScopeIds.Concat(second.ScopeIds).ToHashSet(),
        Relations = first.Relations.Concat(second.Relations).Distinct().ToArray(),
        DirectTestCaseLinks = first.DirectTestCaseLinks.Concat(second.DirectTestCaseLinks).Distinct().ToArray()
    };

    private static string? GetString(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;

    private static string? GetString(JsonElement value, string property, string? nestedProperty = null)
    {
        RequireObject(value, property);
        if (!value.TryGetProperty(property, out var propertyValue))
        {
            return null;
        }

        if (nestedProperty is not null && propertyValue.ValueKind == JsonValueKind.Object)
        {
            if (!propertyValue.TryGetProperty(nestedProperty, out var nested))
            {
                return null;
            }

            if (nested.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                throw new TfsProtocolException($"TFS property '{property}.{nestedProperty}' must be scalar.");
            }

            return nested.ValueKind == JsonValueKind.Null ? null : nested.ToString();
        }

        if (nestedProperty is not null)
        {
            throw new TfsProtocolException($"TFS property '{property}' must be an object.");
        }

        if (propertyValue.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            throw new TfsProtocolException($"TFS property '{property}' must be scalar.");
        }

        return propertyValue.ValueKind == JsonValueKind.Null ? null : propertyValue.ToString();
    }

    private static int GetInt(JsonElement value, string property, string? nestedProperty = null) =>
        int.TryParse(GetString(value, property, nestedProperty), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;

    private static long GetLong(JsonElement value, string property) =>
        long.TryParse(GetString(value, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;

    private static DateTimeOffset? GetDate(IReadOnlyDictionary<string, object?> fields, string key) =>
        DateTimeOffset.TryParse(GetString(fields, key), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result) ? result : null;

    private static DateTimeOffset? GetDate(JsonElement value, string property) =>
        DateTimeOffset.TryParse(GetString(value, property), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result) ? result : null;

    private static DateOnly? ParseDateOnly(string? value) =>
        DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) ? result : null;

    private static TestOutcome MapOutcome(string? outcome) => outcome?.Trim().ToLowerInvariant() switch
    {
        "passed" => TestOutcome.Passed,
        "failed" => TestOutcome.Failed,
        "blocked" => TestOutcome.Blocked,
        "notapplicable" or "not applicable" => TestOutcome.NotApplicable,
        "notexecuted" or "notrun" or "not run" => TestOutcome.NotRun,
        "paused" => TestOutcome.Paused,
        _ => TestOutcome.Unspecified,
    };

    private static bool TryGetWorkItemId(string url, out int id)
    {
        var match = System.Text.RegularExpressions.Regex.Match(url, @"(?:workItems|workitems)/(?<id>\d+)(?:$|[?/])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return int.TryParse(match.Groups["id"].Value, out id);
    }

    private static string? GetHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static string? TryGetString(JsonElement value, string property) =>
        RequireObject(value, property).TryGetProperty(property, out var propertyValue) ? propertyValue.ToString() : null;

    private static string? SanitizeVersion(string? value) =>
        value is null ? null : new string(value.Where(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_').ToArray());

    private static bool IsSupportedServerVersion(string? value)
    {
        // If no version string is returned but the connection data API responded
        // successfully, assume Azure DevOps Server 2020+ (API version 6.x).
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (value.Contains("2018", StringComparison.OrdinalIgnoreCase) || value.Contains("2019", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (value.Contains("Azure DevOps Server 2020", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Azure DevOps Server 2022", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("2020", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("2022", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var match = System.Text.RegularExpressions.Regex.Match(value, @"^(?<major>\d+)(?:\.\d+)+$");
        return match.Success && int.TryParse(match.Groups["major"].Value, out var major) && major is 17 or 18 or 19;
    }

    private static Uri AddQuery(Uri uri, string name, string value)
    {
        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        return new Uri(uri + separator + Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value));
    }

    private sealed record RawWorkItem(
        Guid CollectionId,
        Guid ProjectId,
        int Id,
        IReadOnlyDictionary<string, object?> Fields,
        JsonElement Relations);
}
