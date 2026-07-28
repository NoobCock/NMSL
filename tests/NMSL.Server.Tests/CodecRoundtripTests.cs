using System.Collections;
using System.Reflection;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

public class CodecRoundtripTests
{
    [Fact]
    public void EveryMsgType_RoundtripsWithPopulatedFields()
    {
        foreach (var type in Enum.GetValues<MsgType>())
        {
            int seed = (int)type * 37;
            var original = Codec.Create(type);
            FillObject(original, ref seed);

            byte[] payload = Codec.Encode(original);
            var decoded = Codec.Decode(payload);

            Assert.Equal(type, decoded.Type);
            AssertDeepEqual(original, decoded, type.ToString());
        }
    }

    [Fact]
    public void Framing_RoundtripsThroughStream()
    {
        var msg = new ErrorMsg { Code = "code", Message = "message text" };
        using var ms = new MemoryStream();
        Framing.WriteMessage(ms, msg);
        Framing.WriteMessage(ms, new Ping { UnixMs = 12345 });
        ms.Position = 0;

        var first = Assert.IsType<ErrorMsg>(Framing.ReadMessage(ms));
        Assert.Equal("code", first.Code);
        Assert.Equal("message text", first.Message);
        var second = Assert.IsType<Ping>(Framing.ReadMessage(ms));
        Assert.Equal(12345, second.UnixMs);
        Assert.Null(Framing.ReadMessage(ms)); // clean EOF
    }

    [Fact]
    public void Framing_RejectsInvalidLength()
    {
        using var ms = new MemoryStream(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x00 });
        Assert.Throws<InvalidDataException>(() => Framing.ReadMessage(ms));
    }

    // ---------- reflection helpers ----------

    private static void FillObject(object obj, ref int seed)
    {
        foreach (var f in obj.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            f.SetValue(obj, FillValue(f.FieldType, ref seed));
    }

    private static object FillValue(Type t, ref int seed)
    {
        seed++;
        if (t == typeof(string)) return "s" + seed;
        if (t == typeof(bool)) return seed % 2 == 0;
        if (t == typeof(byte)) return (byte)(seed % 200);
        if (t == typeof(int)) return seed * 3 + 1;
        if (t == typeof(long)) return seed * 1000L + 7;
        if (t == typeof(float)) return seed + 0.25f;
        if (t == typeof(byte[])) return new byte[] { 1, 2, (byte)(seed % 250) };
        if (t.IsEnum)
        {
            var values = Enum.GetValues(t);
            return values.GetValue(seed % values.Length)!;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (IList)Activator.CreateInstance(t)!;
            var element = t.GetGenericArguments()[0];
            for (int i = 0; i < 2; i++)
                list.Add(FillValue(element, ref seed));
            return list;
        }
        // Nested DTO (PlayerProfile, MatchRules, ...).
        var nested = Activator.CreateInstance(t)!;
        FillObject(nested, ref seed);
        return nested;
    }

    private static void AssertDeepEqual(object? a, object? b, string path)
    {
        if (a is null && b is null)
            return;
        Assert.True(a != null && b != null, $"{path}: null mismatch ({a ?? "null"} vs {b ?? "null"})");
        var t = a!.GetType();
        Assert.True(t == b!.GetType(), $"{path}: type mismatch {t} vs {b.GetType()}");

        if (t.IsPrimitive || t.IsEnum || t == typeof(string))
        {
            Assert.True(a.Equals(b), $"{path}: {a} != {b}");
            return;
        }
        if (a is byte[] bytesA)
        {
            Assert.Equal(bytesA, (byte[])b);
            return;
        }
        if (a is IList listA)
        {
            var listB = (IList)b;
            Assert.True(listA.Count == listB.Count, $"{path}: count {listA.Count} != {listB.Count}");
            for (int i = 0; i < listA.Count; i++)
                AssertDeepEqual(listA[i], listB[i], $"{path}[{i}]");
            return;
        }
        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            AssertDeepEqual(f.GetValue(a), f.GetValue(b), $"{path}.{f.Name}");
    }
}
