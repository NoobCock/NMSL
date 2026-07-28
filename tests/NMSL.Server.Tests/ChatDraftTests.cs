using NMSL.Shared;
using Xunit;

namespace NMSL.Server.Tests;

public class ChatDraftTests
{
    [Fact]
    public void ApplyInputString_AppendsPrintableChars()
    {
        Assert.Equal("hi", ChatDraft.ApplyInputString("", "hi", 200));
        Assert.Equal("hello", ChatDraft.ApplyInputString("hel", "lo", 200));
    }

    [Fact]
    public void ApplyInputString_BackspaceRemoves()
    {
        Assert.Equal("ab", ChatDraft.ApplyInputString("abc", "\b", 200));
        Assert.Equal("", ChatDraft.ApplyInputString("a", "\b\b\b", 200));
    }

    [Fact]
    public void ApplyInputString_IgnoresCrLfTabAndCapsLength()
    {
        Assert.Equal("ab", ChatDraft.ApplyInputString("a", "b\n\r\tx", 2));
        Assert.Equal("ab", ChatDraft.ApplyInputString("ab", "cdef", 2));
    }

    [Fact]
    public void ApplyInputString_NullDraftIsEmpty()
    {
        Assert.Equal("z", ChatDraft.ApplyInputString(null!, "z", 10));
    }
}
