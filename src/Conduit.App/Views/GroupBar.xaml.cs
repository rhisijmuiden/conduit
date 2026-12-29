using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Conduit.App.ViewModels;

namespace Conduit.App.Views;

/// <summary>The open group, in a bar between the tabs and the session. DataContext = <see cref="MainViewModel"/>.</summary>
public partial class GroupBar : UserControl
{
    private const double ArrowStep = 60;

    public GroupBar()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.PropertyChanged -= OnShellChanged;
            if (e.NewValue is MainViewModel vm) vm.PropertyChanged += OnShellChanged;
        };
    }

    private ScrollViewer? Scroller => Chips.Template?.FindName("Scroller", Chips) as ScrollViewer;

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Later: the bar has to be laid out for the new group first.
        if (e.PropertyName is nameof(MainViewModel.OpenGroup) or nameof(MainViewModel.ActiveSession))
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShowCurrent);
    }

    /// <summary>Scrolls to the connection that is on screen.</summary>
    private void ShowCurrent()
    {
        if (!IsVisible || (DataContext as MainViewModel)?.OpenGroup is not { } group) return;
        for (var i = 0; i < group.Hosts.Count; i++)
        {
            if (!group.Hosts[i].IsCurrent) continue;
            if (Chips.Template?.FindName("Presenter", Chips) is ItemsPresenter presenter && VisualTreeHelper.GetChildrenCount(presenter) > 0
                && VisualTreeHelper.GetChild(presenter, 0) is VirtualizingPanel panel && i < Chips.Items.Count)
                panel.BringIndexIntoViewPublic(i);
            return;
        }
    }

    private void NameButton_Click(object sender, RoutedEventArgs e)
    {
        GroupMenu.DataContext = DataContext;
        GroupMenu.PlacementTarget = NameButton;
        GroupMenu.Placement = PlacementMode.Bottom;
        GroupMenu.IsOpen = true;
    }

    private void Scroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var s = (ScrollViewer)sender;
        Arrows.Visibility = s.ScrollableWidth > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        LeftArrow.IsEnabled = s.HorizontalOffset > 0.5;
        RightArrow.IsEnabled = s.HorizontalOffset < s.ScrollableWidth - 0.5;
    }

    private void Chips_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Scroller is not { ScrollableWidth: > 0 }) return;
        ScrollBy(-e.Delta);
        e.Handled = true;
    }

    private void LeftArrow_Click(object sender, RoutedEventArgs e) => ScrollBy(-ArrowStep);

    private void RightArrow_Click(object sender, RoutedEventArgs e) => ScrollBy(ArrowStep);

    private void ScrollBy(double delta)
    {
        if (Scroller is { } s) s.ScrollToHorizontalOffset(s.HorizontalOffset + delta);
    }
}
