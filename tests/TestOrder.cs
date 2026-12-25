using System.Security.Cryptography;
using System.Text;
using BreakingB.TestOrdering;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestCollectionOrderer(typeof(TestOrder))]
[assembly: TestClassOrderer(typeof(TestOrder))]
[assembly: TestMethodOrderer(typeof(TestOrder))]
[assembly: TestCaseOrderer(typeof(TestOrder))]

namespace BreakingB.TestOrdering;

/// <summary>
/// Runs tests in an order that depends only on their names. xUnit's own order also depends on the folder the tests were
/// built in, so a test that relied on another one's leftovers could pass on one machine and always fail on another.
/// <c>BREAKINGB_TEST_ORDER</c>, any text, gives another order, to find such tests.
/// </summary>
public sealed class TestOrder : ITestCollectionOrderer, ITestClassOrderer, ITestMethodOrderer, ITestCaseOrderer
{
    private static readonly string Shuffle = Environment.GetEnvironmentVariable("BREAKINGB_TEST_ORDER") ?? "";

    // A collection's name ends in an identifier made from the build folder.
    public IReadOnlyCollection<T> OrderTestCollections<T>(IReadOnlyCollection<T> testCollections) where T : ITestCollection =>
        Order(testCollections, c => c.TestCollectionDisplayName.Split(" (id:")[0]);

    public IReadOnlyCollection<T?> OrderTestClasses<T>(IReadOnlyCollection<T?> testClasses) where T : notnull, ITestClass =>
        Order(testClasses, c => c?.TestClassName);

    public IReadOnlyCollection<T?> OrderTestMethods<T>(IReadOnlyCollection<T?> testMethods) where T : notnull, ITestMethod =>
        Order(testMethods, m => m?.MethodName);

    public IReadOnlyCollection<T> OrderTestCases<T>(IReadOnlyCollection<T> testCases) where T : notnull, ITestCase =>
        Order(testCases, c => c.TestCaseDisplayName);

    private static T[] Order<T>(IReadOnlyCollection<T> items, Func<T, string?> name) =>
        [.. items.Select(i => (Item: i, Name: name(i) ?? ""))
            .OrderBy(i => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Shuffle}\n{i.Name}"))), StringComparer.Ordinal)
            .Select(i => i.Item)];
}
