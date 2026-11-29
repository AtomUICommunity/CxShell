using Avalonia.Input;
using CxShell.Services;

namespace CxShell.Tests;

public sealed class RdpKeyboardScancodesTests
{
    [Theory]
    [InlineData(Key.NumPad0, 0x52)]
    [InlineData(Key.NumPad1, 0x4F)]
    [InlineData(Key.NumPad2, 0x50)]
    [InlineData(Key.NumPad3, 0x51)]
    [InlineData(Key.NumPad4, 0x4B)]
    [InlineData(Key.NumPad5, 0x4C)]
    [InlineData(Key.NumPad6, 0x4D)]
    [InlineData(Key.NumPad7, 0x47)]
    [InlineData(Key.NumPad8, 0x48)]
    [InlineData(Key.NumPad9, 0x49)]
    public void NumPadDigitScancode_MatchesPs2KeypadGrid(Key key, uint expected)
    {
        Assert.Equal(expected, RdpKeyboardScancodes.NumPadDigitScancode(key));
    }

    [Fact]
    public void NumPadDigitScancode_ReturnsZeroOutsideTheKeypad()
    {
        Assert.Equal(0u, RdpKeyboardScancodes.NumPadDigitScancode(Key.D1));
        Assert.Equal(0u, RdpKeyboardScancodes.NumPadDigitScancode(Key.Decimal));
        Assert.Equal(0u, RdpKeyboardScancodes.NumPadDigitScancode(Key.Add));
        Assert.Equal(0u, RdpKeyboardScancodes.NumPadDigitScancode(Key.None));
    }

    [Fact]
    public void NumPadDigits_DoNotCollideWithKeypadDecimalOrFunctionKeys()
    {
        // The old 0x52 + digit arithmetic sent NumPad1 as the keypad decimal
        // (0x53) and NumPad5/NumPad6 as F11/F12 (0x57/0x58), which is why the
        // numeric keypad typed garbage or nothing in RDP sessions.
        var scancodes = new HashSet<uint>();
        for (var key = Key.NumPad0; key <= Key.NumPad9; key++)
            scancodes.Add(RdpKeyboardScancodes.NumPadDigitScancode(key));

        Assert.Equal(10, scancodes.Count);
        Assert.DoesNotContain(0x53u, scancodes); // keypad .
        Assert.DoesNotContain(0x57u, scancodes); // F11
        Assert.DoesNotContain(0x58u, scancodes); // F12
    }

    [Fact]
    public void NumPadDigits_MatchTheNonExtendedNavigationScancodes()
    {
        // The keypad shares its scancodes with the navigation block: NumPad7
        // is the non-extended Home, NumPad8 the non-extended Up, and so on.
        // The remote side decides digits versus navigation from its own
        // NumLock state, exactly like a physical keyboard plugged into it.
        Assert.Equal(0x0100 | 0x47u, RdpKeyboardScancodes.NumPadDigitScancode(Key.NumPad7) | 0x0100);
        Assert.Equal(0x0100 | 0x48u, RdpKeyboardScancodes.NumPadDigitScancode(Key.NumPad8) | 0x0100);
        Assert.Equal(0x0100 | 0x4Du, RdpKeyboardScancodes.NumPadDigitScancode(Key.NumPad6) | 0x0100);
        Assert.Equal(0x0100 | 0x50u, RdpKeyboardScancodes.NumPadDigitScancode(Key.NumPad2) | 0x0100);
    }

    [Fact]
    public void IsLockKey_MatchesTheToggleKeys()
    {
        Assert.True(RdpKeyboardScancodes.IsLockKey(Key.NumLock));
        Assert.True(RdpKeyboardScancodes.IsLockKey(Key.CapsLock));
        Assert.True(RdpKeyboardScancodes.IsLockKey(Key.Scroll));
        Assert.False(RdpKeyboardScancodes.IsLockKey(Key.NumPad1));
        Assert.False(RdpKeyboardScancodes.IsLockKey(Key.F5));
        Assert.False(RdpKeyboardScancodes.IsLockKey(Key.None));
    }
}
