using System;
using AtomUI.Desktop.Controls;
using Avalonia.Interactivity;
using CxShell.ViewModels;

namespace CxShell.Views;

public partial class SettingsCenterWindow : Window
{
    protected override Type StyleKeyOverride { get; } = typeof(Window);

    public SettingsCenterWindow()
    {
        InitializeComponent();
    }

    public SettingsCenterWindow(SettingsCenterViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        viewModel.ApplicationSettings.ConfirmRemoveKnownHostAsync = hostKey =>
            AtomUiDialogService.ShowConfirmAsync(
                this,
                viewModel.ApplicationSettings.RemoveKnownHostConfirmTitleText,
                viewModel.ApplicationSettings.BuildRemoveKnownHostConfirmMessage(hostKey));
        viewModel.ApplicationSettings.ConfirmRemoveRdpCertificateAsync = certificate =>
            AtomUiDialogService.ShowConfirmAsync(
                this,
                viewModel.ApplicationSettings.RemoveRdpCertificateConfirmTitleText,
                viewModel.ApplicationSettings.BuildRemoveRdpCertificateConfirmMessage(certificate));
        Closed += (_, _) => viewModel.Dispose();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
