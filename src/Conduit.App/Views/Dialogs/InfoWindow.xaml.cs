using Conduit.App.ViewModels;

namespace Conduit.App.Views.Dialogs;

public partial class InfoWindow : DialogWindow
{
    public InfoWindow(InfoViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        Closed += (_, _) => vm.Cancel();
    }
}
