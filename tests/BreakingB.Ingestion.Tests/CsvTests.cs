using BreakingB.Ingestion.Reading;
using Xunit;

namespace BreakingB.Ingestion.Tests;

[Trait("Req", "ING-05")]
public sealed class CsvTests
{
    [Theory]
    [InlineData("a,b\nc,d", "a|b/c|d")]
    [InlineData("a,b\r\nc,d\r\n", "a|b/c|d")]
    [InlineData("\"a,\"\"b\"\"\",\"c\nd\"\n", "a,\"b\"|c\nd")]
    [InlineData("a\n\nb\n", "a//b")]
    [InlineData("a,,\n", "a||")]
    public void Reads_records(string text, string expected) =>
        Assert.Equal(expected, string.Join('/', Csv.Read(new StringReader(text)).Select(r => string.Join('|', r))));

    [Fact]
    public void Reads_tabs() => Assert.Equal(["a,b", "c"], Csv.Read(new StringReader("a,b\tc"), '\t').Single());

    [Theory]
    [InlineData("\"12\"3,x\n")]
    [InlineData("1\"2,x\n")]
    [InlineData("\"12,x\n")]
    [InlineData("a\n\"12")]
    public void Malformed_quotes_are_refused_without_quoting_the_content(string text)
    {
        var error = Assert.Throws<ContentException>(() => Csv.Read(new StringReader(text)).ToList());
        Assert.DoesNotContain("12", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unclosed_quote_does_not_swallow_the_file() =>
        Assert.Throws<ContentException>(() => Csv.Read(new StringReader("\"" + string.Concat(Enumerable.Repeat("a,b\n", 100_000)))).First());

    [Fact]
    [Trait("Req", "EXP-03")]
    public void Written_records_keep_their_numbers()
    {
        string[][] records = [["a", "b"], [], ["c\"", "d,\n"], [string.Empty, "e"]];
        using var writer = new StringWriter();
        Csv.Write(writer, records);
        var read = Csv.Read(new StringReader(writer.ToString())).ToList();
        Assert.Equal(4, read.Count);
        Assert.Equal(records[2], read[2]);
        Assert.Equal(records[3], read[3]);
    }
}
