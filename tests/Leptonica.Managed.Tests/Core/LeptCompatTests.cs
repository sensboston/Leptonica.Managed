using System;
using Leptonica;
using Xunit;

namespace Leptonica.Managed.Tests.Core;

// LeptCompat: C error semantics (NULL / error code instead of an exception) for callers that port
// C code which checks Leptonica results.
public sealed class LeptCompatTests
{
    [Fact]
    public void CallOrNullReturnsNullWhereCReturnsNull()
    {
        Pix pixs = Pix.Create(20, 10, 1);
        // morph.c pixCloseBrick: ERROR_PTR("hsize and vsize not >= 1") returns NULL.
        Pix? pixd = LeptCompat.CallOrNull(() => Pix.CloseBrick(null, pixs, 0, 3));
        Assert.Null(pixd);
    }

    [Fact]
    public void CallOrNullReturnsTheResultOnSuccess()
    {
        Pix pixs = Pix.Create(20, 10, 1);
        Pix? pixd = LeptCompat.CallOrNull(() => Pix.CloseBrick(null, pixs, 3, 3));
        Assert.NotNull(pixd);
        Assert.Equal(20, pixd!.Width);
    }

    [Fact]
    public void CallOrErrorReturnsOneOnACErrorAndZeroOnSuccess()
    {
        Pix pixs = Pix.Create(20, 10, 1);
        Assert.Equal(1, LeptCompat.CallOrError(() => Pix.CloseBrick(null, pixs, 3, 0)));
        Assert.Equal(0, LeptCompat.CallOrError(() => Pix.CloseBrick(null, pixs, 3, 3)));
    }

    [Fact]
    public void OtherExceptionsAreNotSwallowed()
    {
        Assert.Throws<InvalidOperationException>(() => LeptCompat.CallOrNull<Pix>(() => throw new InvalidOperationException("bug")));
        Assert.Throws<IndexOutOfRangeException>(() => LeptCompat.CallOrError(() => throw new IndexOutOfRangeException()));
        // A plain ArgumentException is not a C error path (for example a .NET API check).
        Assert.ThrowsAny<ArgumentException>(() => LeptCompat.CallOrNull<Pix>(() => throw new ArgumentException("not leptonica")));
    }

    [Fact]
    public void CErrorsAreStillArgumentExceptionsForExistingCatchBlocks()
    {
        Pix pixs = Pix.Create(20, 10, 1);
        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => Pix.CloseBrick(null, pixs, 0, 0));
        Assert.IsType<LeptonicaArgumentException>(e);
        Assert.Equal("Error in pixCloseBrick: hsize and vsize not >= 1", e.Message);
        Assert.True(LeptCompat.IsCError(e));
        Assert.True(LeptCompat.IsCError(new LeptonicaException("Error in x: y")));
    }
}
