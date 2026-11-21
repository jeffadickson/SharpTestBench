using System.Buffers;
using System.Globalization;
using System.Text;
#if NET11_0_OR_GREATER
using System.Text.Unicode;
#endif
using System.Xml;
using System.Xml.Linq;

namespace SharpTestBench;

internal static class JunitReport
{
    static readonly SearchValues<char> DisallowedXmlChars = SearchValues.Create(
        "\u0000\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u000B\u000C\u000E\u000F" +
        "\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F\u007F\uFFFE\uFFFF");

    // XML 1.0 cannot carry every character permitted in an exception string.
    // Keep the JSON evidence intact and make rejected UTF-16 units visible in XML.
    internal static string Text(string? text)
    {
        if (text is null) return "";
        var span = text.AsSpan();
        if (!span.ContainsAny(DisallowedXmlChars)
#if NET11_0_OR_GREATER
            && Utf16.IsValid(span)
#else
            && !span.ContainsAnyInRange('\uD800', '\uDFFF')
#endif
           )
            return text;
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (char.IsHighSurrogate(value) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                result.Append(value).Append(text[++i]);
            }
            else if (XmlConvert.IsXmlChar(value) && value != 127) result.Append(value);
            else result.Append("#x").Append(((int)value).ToString(value <= 255 ? "X2" : "X4", CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }

    static string ClassName(TestResult result)
    {
        var separator = result.QualifiedName?.LastIndexOf('.') ?? -1;
        return separator > 0 ? Text(result.QualifiedName![..separator]) : "SharpTestBench";
    }

    internal static XDocument Create(IReadOnlyList<TestResult> results)
    {
        var suite = new XElement("testsuite",
            new XAttribute("tests", results.Count),
            new XAttribute("failures", results.Count(x => x.Status == "failed")),
            new XAttribute("skipped", results.Count(x => x.Status == "skipped")),
            results.Select(x => new XElement("testcase",
                new XAttribute("name", Text(x.Name)), new XAttribute("classname", ClassName(x)), new XAttribute("time", x.Seconds),
                x.Status == "failed" ? new XElement("failure", Text(x.Error)) :
                x.Status == "skipped" ? new XElement("skipped", Text(x.Error)) : null)));
        return new XDocument(suite);
    }
}
