using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>contract_status changes only through RentalContractTransitions, which asks the Domain.</summary>
public sealed partial class ContractStatusWriteGuardTests
{
    [Fact]
    public void Only_the_transition_helper_assigns_a_contract_status()
    {
        var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src"));
        var writers = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(path => StatusWrite().IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetFileName(path)!)
            .ToArray();

        Assert.Equal(["RentalContractTransitions.cs"], writers);
    }

    // An assignment, or an ExecuteUpdate; not ==, != or an object initializer.
    [GeneratedRegex(@"\.contract_status\s*=(?![=>])|SetProperty\([^,]*contract_status")]
    private static partial Regex StatusWrite();

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
