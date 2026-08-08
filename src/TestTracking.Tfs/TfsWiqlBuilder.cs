using System.Text;

namespace TestTracking.Tfs;

public sealed class TfsWiqlBuilder
{
    public string BuildQuery(IEnumerable<TfsScope> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        var groups = scopes
            .Select(BuildScopePredicate)
            .Distinct(StringComparer.Ordinal)
            .Where(value => value.Length != 0)
            .ToArray();

        if (groups.Length == 0)
        {
            throw new ArgumentException("At least one non-empty scope is required.", nameof(scopes));
        }

        var where = groups.Length == 1 ? groups[0] : $"({string.Join(") OR (", groups)})";
        return "SELECT [System.Id] FROM WorkItems WHERE " + where + " ORDER BY [System.Id]";
    }

    private static string BuildScopePredicate(TfsScope scope)
    {
        if (string.IsNullOrWhiteSpace(scope.AreaPath) || string.IsNullOrWhiteSpace(scope.IterationPath))
        {
            throw new ArgumentException("Scope area and iteration paths are required.", nameof(scope));
        }

        return $"([System.AreaPath] UNDER '{Escape(scope.AreaPath)}' AND [System.IterationPath] UNDER '{Escape(scope.IterationPath)}')";
    }

    private static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
}
