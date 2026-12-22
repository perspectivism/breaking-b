using System.Text;
using BreakingB.Admin;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The first line of an uploaded description file, as the server reads it (CPT-03); the web app checks the same
/// (cpt-parts.spec.ts). A Level II code stands in a row so that a file passing the header fails on its first row.
/// </summary>
public sealed class UploadFormatTests
{
    [Theory]
    [Trait("Req", "CPT-03")]
    [InlineData("code,type,description\nA0428,short,x")]
    [InlineData("\r\n\ncode,type,description\r\nA0428,short,x")]
    [InlineData("code,type,description\rA0428,short,x")]
    [InlineData("\uFEFF\"code\",\"type\",\"description\"\nA0428,short,x")]
    public void A_header_the_web_app_takes_is_taken(string text)
    {
        var refused = Assert.Throws<AdminException>(() => UploadFormat.Read(Encoding.UTF8.GetBytes(text)));
        Assert.EndsWith("the code is not a CPT code.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CPT-03")]
    public void A_UTF_16_file_is_not_UTF_8_text() =>
        Assert.Equal("The file is not UTF-8 text.", Assert.Throws<AdminException>(() => UploadFormat.Read(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("code,type,description")).ToArray())).Message);
}
