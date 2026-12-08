
using Avalonia.Controls;
using Avalonia.Interactivity;
using RandomVideoDistributor.ViewModels;
using System;

namespace RandomVideoDistributor.Views;

public partial class ProgressWindow : Window
{
    public event EventHandler? CancelRequested;

    public ProgressWindow()
    {
        InitializeComponent();
    }

    public ProgressWindow(ProgressViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
    }

    private void CancelButton_Click(
        object? sender,
        RoutedEventArgs e)
    {
        if (DataContext is not ProgressViewModel viewModel)
        {
            return;
        }

        if (viewModel.IsCancelling)
        {
            return;
        }

        viewModel.IsCancelling = true;
        viewModel.StatusMessage = "جارٍ إلغاء العملية...";

        CancelRequested?.Invoke(this, EventArgs.Empty);
    }
}
