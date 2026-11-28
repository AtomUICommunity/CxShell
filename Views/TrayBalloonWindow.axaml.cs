using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace CxShell.Views;

/// <summary>
/// Lightweight balloon shown next to the notification area the first time the
/// main window is hidden instead of closed. Avalonia's tray icon has no balloon
/// API of its own, so this is a borderless, non-activating window that docks
/// itself to the bottom right of the working area and dismisses itself.
/// </summary>
public partial class TrayBalloonWindow : AtomUI.Desktop.Controls.Window
{
    private static readonly TimeSpan DisplayDuration = TimeSpan.FromSeconds(7);

    private readonly DispatcherTimer _dismissTimer;

    protected override Type StyleKeyOverride { get; } = typeof(AtomUI.Desktop.Controls.Window);

    /// <summary>Raised when the user clicks the balloon, so the host can restore the main window.</summary>
    public event EventHandler? BalloonClicked;

    public TrayBalloonWindow()
    {
        InitializeComponent();

        _dismissTimer = new DispatcherTimer { Interval = DisplayDuration };
        _dismissTimer.Tick += (_, _) => Close();

        Opened += (_, _) =>
        {
            PositionOnWorkingArea();
            _dismissTimer.Start();
        };
        // The height of a SizeToContent window is only final after the first
        // layout pass, which lands after Opened: without this the balloon is
        // placed as if it were as tall as the last measured size and ends up
        // floating in the middle of the screen.
        LayoutUpdated += (_, _) => PositionOnWorkingArea();
        Closed += (_, _) => _dismissTimer.Stop();
        PointerPressed += (_, _) => BalloonClicked?.Invoke(this, EventArgs.Empty);
    }

    public void SetContent(string title, string message)
    {
        TitleText.Text = title;
        MessageText.Text = message;
    }

    private void PositionOnWorkingArea()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null)
            return;

        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(Bounds.Width * scaling);
        var height = (int)Math.Ceiling(Bounds.Height * scaling);
        var margin = (int)Math.Round(12 * scaling);

        var target = new PixelPoint(
            Math.Max(area.X, area.Right - width - margin),
            Math.Max(area.Y, area.Bottom - height - margin));

        if (Position != target)
            Position = target;
    }
}
