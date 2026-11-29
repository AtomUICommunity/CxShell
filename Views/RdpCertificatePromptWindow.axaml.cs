using System;
using Avalonia.Interactivity;
using CxShell.Models;
using CxShell.ViewModels;

namespace CxShell.Views;

public partial class RdpCertificatePromptWindow : AtomUI.Desktop.Controls.Window
{
    private bool _hasResult;

    protected override Type StyleKeyOverride { get; } = typeof(AtomUI.Desktop.Controls.Window);

    public RdpCertificatePromptWindow()
    {
        InitializeComponent();
    }

    public RdpCertificatePromptWindow(RdpCertificatePromptViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        CloseWithResult(RdpCertificateDecision.Reject);
    }

    private void OnTrustOnceClick(object? sender, RoutedEventArgs e)
    {
        CloseWithResult(RdpCertificateDecision.TrustOnce);
    }

    private void OnTrustPermanentlyClick(object? sender, RoutedEventArgs e)
    {
        CloseWithResult(RdpCertificateDecision.TrustPermanently);
    }

    private void CloseWithResult(RdpCertificateDecision decision)
    {
        if (_hasResult)
            return;

        _hasResult = true;
        Close(decision);
    }
}
