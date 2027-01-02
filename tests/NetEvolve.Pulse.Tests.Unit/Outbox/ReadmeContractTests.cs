namespace NetEvolve.Pulse.Tests.Unit.Outbox;

using System.Text.RegularExpressions;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Outbox;
using TUnit.Core;

/// <summary>
/// Code shown in the package READMEs must exist in the packages.
/// </summary>
[TestGroup("Outbox")]
public sealed partial class ReadmeContractTests
{
    [Test]
    [Arguments("EntityFramework.README.md")]
    [Arguments("SQLite.README.md")]
    public async Task Readme_UsedNamespaces_Exist(string readme, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var content = await ReadAsync(readme, cancellationToken).ConfigureAwait(false);
        var namespaces = new[] { typeof(ModelBuilderExtensions), typeof(SQLiteExtensions), typeof(OutboxOptions) }
            .SelectMany(type => type.Assembly.GetExportedTypes())
            .Select(type => type.Namespace)
            .ToHashSet(StringComparer.Ordinal);

        var unknown = UsingPulse()
            .Matches(content)
            .Select(match => match.Groups[1].Value)
            .Where(name => !namespaces.Contains(name))
            .ToArray();

        _ = await Assert.That(unknown).IsEmpty();
    }

    [Test]
    public async Task EntityFrameworkReadme_ConfigurationTypes_ArePublic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var content = await ReadAsync("EntityFramework.README.md", cancellationToken).ConfigureAwait(false);
        var exported = typeof(ModelBuilderExtensions)
            .Assembly.GetExportedTypes()
            .Select(type => type.Name)
            .ToHashSet(StringComparer.Ordinal);

        var unknown = ConfigurationType()
            .Matches(content)
            .Select(match => match.Value)
            .Where(name => !exported.Contains(name))
            .ToArray();

        _ = await Assert.That(unknown).IsEmpty();
    }

    [Test]
    public async Task SQLiteReadme_AssignedOptions_Exist(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var content = await ReadAsync("SQLite.README.md", cancellationToken).ConfigureAwait(false);

        var unknown = OptionAssignment()
            .Matches(content)
            .Select(match => match.Groups[1].Value)
            .Where(name => typeof(OutboxOptions).GetProperty(name) is null)
            .ToArray();

        _ = await Assert.That(unknown).IsEmpty();
    }

    private static Task<string> ReadAsync(string file, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, file), cancellationToken);
    }

    [GeneratedRegex(@"^using (NetEvolve\.[\w.]+);", RegexOptions.Multiline)]
    private static partial Regex UsingPulse();

    [GeneratedRegex(@"\bOutboxMessageConfiguration\w*")]
    private static partial Regex ConfigurationType();

    [GeneratedRegex(@"\bopts\.(\w+) =")]
    private static partial Regex OptionAssignment();
}
