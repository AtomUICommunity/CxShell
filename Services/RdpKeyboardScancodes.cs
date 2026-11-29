using Avalonia.Input;

namespace CxShell.Services;

/// <summary>
/// Translates Avalonia keys into the PS/2 set-1 scancodes that RDP keyboard
/// events carry. The numeric keypad is a physical grid, not a linear range:
/// only NumPad0 sits at 0x52 while digits 1-9 occupy 0x47-0x51, so the
/// scancodes cannot be derived from the Key enum order (0x52 + digit sends
/// NumPad1 as the keypad decimal 0x53 and NumPad5/NumPad6 as F11/F12).
/// </summary>
public static class RdpKeyboardScancodes
{
    /// <summary>
    /// Returns the non-extended keypad scancode for a numpad digit key, or 0
    /// when the key is not one of <see cref="Key.NumPad0"/>-<see cref="Key.NumPad9"/>.
    /// </summary>
    public static uint NumPadDigitScancode(Key key) => key switch
    {
        Key.NumPad0 => 0x52,
        Key.NumPad1 => 0x4F,
        Key.NumPad2 => 0x50,
        Key.NumPad3 => 0x51,
        Key.NumPad4 => 0x4B,
        Key.NumPad5 => 0x4C,
        Key.NumPad6 => 0x4D,
        Key.NumPad7 => 0x47,
        Key.NumPad8 => 0x48,
        Key.NumPad9 => 0x49,
        _ => 0
    };

    /// <summary>
    /// Whether the key is a toggle key whose local LED state should be
    /// re-asserted to the remote session through a synchronize event.
    /// </summary>
    public static bool IsLockKey(Key key) =>
        key is Key.NumLock or Key.CapsLock or Key.Scroll;
}
