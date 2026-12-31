using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests;

/// <summary>Test từng ca vector canonical (mỗi ca là một case xUnit).</summary>
public class CanonicalVectorTests
{
    private static string VectorsRoot => VectorLoader.FindVectorsRoot();

    private static JToken ParseSafe(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json))
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Double,
        };
        return JToken.Load(reader);
    }

    public static IEnumerable<object[]> NumbersCases()
    {
        var path = Path.Combine(VectorsRoot, "canonical", "numbers.json");
        var arr = (JArray)ParseSafe(File.ReadAllText(path));
        foreach (var item in arr)
        {
            yield return new object[]
            {
                (string)item["fn"]!,
                item["in"]!.Value<double>(),
                item["out"]!.Value<long>(),
            };
        }
    }

    [Theory]
    [MemberData(nameof(NumbersCases))]
    public void NumbersVector_Case(string fn, double input, long expected)
    {
        long actual = fn switch
        {
            "roundHalfEven" => Numbers.RoundHalfEven(input),
            "q6" => Numbers.Q6(input),
            "q9" => Numbers.Q9(input),
            "angle" => Numbers.Angle(input),
            _ => throw new Exception($"Unknown fn: {fn}"),
        };
        Assert.Equal(expected, actual);
    }

    public static IEnumerable<object[]> StringsCases()
    {
        var path = Path.Combine(VectorsRoot, "canonical", "strings.json");
        var arr = (JArray)ParseSafe(File.ReadAllText(path));
        foreach (var item in arr)
        {
            yield return new object[] { (string)item["in"]!, (string)item["out"]! };
        }
    }

    [Theory]
    [MemberData(nameof(StringsCases))]
    public void StringsVector_Case(string input, string expected)
    {
        Assert.Equal(expected, CanonicalJson.Canonicalize(input));
    }

    private static IEnumerable<object[]> EntitiesFrom(params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(VectorsRoot, "canonical", file);
            var arr = (JArray)ParseSafe(File.ReadAllText(path));
            foreach (var item in arr)
            {
                yield return new object[]
                {
                    item["in"]!.ToString(Formatting.None),
                    (string)item["body"]!,
                    (string)item["hash"]!,
                };
            }
        }
    }

    public static IEnumerable<object[]> EntitiesCases() => EntitiesFrom("entities.json");

    public static IEnumerable<object[]> BlockEntitiesCases() => EntitiesFrom("block-entities.json");

    public static IEnumerable<object[]> EntitiesFuzzCases() => EntitiesFrom("entities-fuzz.json");

    [Theory]
    [MemberData(nameof(EntitiesCases))]
    [MemberData(nameof(BlockEntitiesCases))]
    [MemberData(nameof(EntitiesFuzzCases))]
    public void EntitiesVector_Case(string inputJson, string expectedBody, string expectedHash)
    {
        var wt = (JObject)ParseSafe(inputJson);
        var (body, hash) = EntityConverter.ToBlob(wt);
        Assert.Equal(expectedBody, body);
        Assert.Equal(expectedHash, hash);
    }

    private static IEnumerable<object[]> BodiesHashesFrom(params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(VectorsRoot, "canonical", file);
            var arr = (JArray)ParseSafe(File.ReadAllText(path));
            foreach (var item in arr)
            {
                yield return new object[]
                {
                    (string)item["body"]!,
                    (string)item["hash"]!,
                };
            }
        }
    }

    public static IEnumerable<object[]> BodiesHashes() => BodiesHashesFrom("entities.json");

    public static IEnumerable<object[]> BlockBodiesHashes() => BodiesHashesFrom("block-entities.json");

    public static IEnumerable<object[]> FuzzBodiesHashes() => BodiesHashesFrom("entities-fuzz.json");

    [Theory]
    [MemberData(nameof(BodiesHashes))]
    [MemberData(nameof(BlockBodiesHashes))]
    [MemberData(nameof(FuzzBodiesHashes))]
    public void EntitiesVector_Roundtrip(string expectedBody, string expectedHash)
    {
        var wt = EntityConverter.FromBlob(expectedBody);
        var (body, hash) = EntityConverter.ToBlob(wt);
        Assert.Equal(expectedBody, body);
        Assert.Equal(expectedHash, hash);
    }

    // Newtonsoft đổi surrogate lẻ thành U+FFFD ngay khi đọc JSON, nên ca `\ud800` của tệp vector
    // đi qua bước đọc bằng một ký tự thay thế rồi được trả lại đúng trước khi gọi Core.
    private const char LoneSurrogateMark = '\ue000';
    private static readonly Regex LoneSurrogate = new(@"(?<!\\)\\ud800(?!\\ud[c-f])");

    private static JToken RestoreLoneSurrogates(JToken root)
    {
        foreach (var value in root.SelectTokens("$..*").OfType<JValue>().Where(v => v.Type == JTokenType.String).ToList())
            value.Value = ((string)value.Value!).Replace(LoneSurrogateMark, '\ud800');
        return root;
    }

    private static IEnumerable<object[]> RejectsFrom(params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(VectorsRoot, "canonical", file);
            var text = File.ReadAllText(path);
            Assert.DoesNotContain(LoneSurrogateMark, text);
            var arr = (JArray)ParseSafe(LoneSurrogate.Replace(text, "\\ue000"));
            foreach (var item in arr)
            {
                // block-rejects.json ghi thân blob ở `body`; hai tệp cũ ghi thành chuỗi ở `in`.
                var token = item["body"] ?? item["in"]!;
                yield return new object[]
                {
                    token.Type == JTokenType.String,
                    token.Type == JTokenType.String ? (string)token! : token.ToString(Formatting.None),
                    (string)item["error"]!,
                };
            }
        }
    }

    public static IEnumerable<object[]> RejectsCases() => RejectsFrom("rejects.json");

    public static IEnumerable<object[]> BlockRejectsCases() => RejectsFrom("block-rejects.json");

    public static IEnumerable<object[]> FuzzRejectsCases() => RejectsFrom("rejects-fuzz.json");

    [Theory]
    [MemberData(nameof(RejectsCases))]
    [MemberData(nameof(BlockRejectsCases))]
    [MemberData(nameof(FuzzRejectsCases))]
    public void RejectsVector_Case(bool isBody, string input, string expectedError)
    {
        var ex = Assert.Throws<CoreException>(() =>
        {
            if (isBody)
            {
                EntityConverter.FromBlob(input);
            }
            else
            {
                EntityConverter.ToBlob((JObject)RestoreLoneSurrogates(ParseSafe(input)));
            }
        });
        Assert.Equal(expectedError, ex.Code);
    }
}
