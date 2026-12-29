using System.Windows;
using Conduit.App.ViewModels;

namespace Conduit.App.Views.Dialogs;

/// <summary>Shows what an update from a master file changes. Enter never applies it when something needs a review.</summary>
public partial class UpdateOverviewWindow : DialogWindow
{
    public UpdateOverviewWindow(UpdateOverviewViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        ApplyButton.IsDefault = !vm.NeedsReview;
        Loaded += (_, _) => (vm.NeedsReview ? CancelButton : ApplyButton).Focus();
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
