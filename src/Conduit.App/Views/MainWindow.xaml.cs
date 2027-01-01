using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.ViewModels;
using Conduit.Core.Model;

namespace Conduit.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _closeConfirmed;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        RegisterShortcuts();
        StateChanged += (_, _) => UpdateMaximizeState();
        Loaded += (_, _) => UpdateMaximizeState();
        Activated += (_, _) =>
        {
            if (_vm.IsLocked) LockScreen.TakeFocus();
            else _ = _vm.RefreshServerIfDueAsync();
        };
        // The view model decides when a refresh is due; this only asks often enough.
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        refresh.Tick += (_, _) => _ = _vm.RefreshServerIfDueAsync();
        Loaded += (_, _) => refresh.Start();
        Closed += (_, _) => refresh.Stop();
    }

    // ---------------- keyboard ----------------

    private void RegisterShortcuts()
    {
        void Bind(ICommand command, Key key, ModifierKeys modifiers = ModifierKeys.None) =>
            InputBindings.Add(new KeyBinding(command, key, modifiers));
        // Ctrl+W, Ctrl+S ... belong to the remote computer while its screen has the keyboard. Ctrl+Tab stays ours: the way out.
        void BindOutsideScreen(ICommand command, Key key, ModifierKeys modifiers) =>
            Bind(new RelayCommand(() => command.Execute(null), () => !RemoteScreenHasKeyboard() && command.CanExecute(null)), key, modifiers);

        BindOutsideScreen(_vm.NewFileCommand, Key.N, ModifierKeys.Control);
        BindOutsideScreen(_vm.OpenFileCommand, Key.O, ModifierKeys.Control);
        BindOutsideScreen(_vm.SaveCommand, Key.S, ModifierKeys.Control);
        BindOutsideScreen(_vm.SaveAsCommand, Key.S, ModifierKeys.Control | ModifierKeys.Shift);
        BindOutsideScreen(_vm.LockCommand, Key.L, ModifierKeys.Control);
        BindOutsideScreen(new RelayCommand(FocusQuickConnect), Key.K, ModifierKeys.Control);
        Bind(_vm.NextSessionCommand, Key.Tab, ModifierKeys.Control);
        Bind(_vm.PreviousSessionCommand, Key.Tab, ModifierKeys.Control | ModifierKeys.Shift);
        BindOutsideScreen(_vm.CloseSessionCommand, Key.W, ModifierKeys.Control);
        BindOutsideScreen(new RelayCommand(OpenFileMenu), Key.F, ModifierKeys.Alt);
    }

    private bool RemoteScreenHasKeyboard() =>
        _vm.ActiveSession?.Protocol == Protocol.Vnc && Keyboard.FocusedElement is Microsoft.Web.WebView2.Wpf.WebView2;

    private void FocusQuickConnect()
    {
        if (!_vm.IsUnlocked) return;
        QuickBox.Focus();
        QuickBox.SelectAll();
    }

    // ---------------- title bar ----------------

    private void FileMenuButton_Click(object sender, RoutedEventArgs e) => OpenFileMenu();

    private void OpenFileMenu()
    {
        var menu = (ContextMenu)FindResource("FileMenu");
        menu.DataContext = _vm;
        menu.PlacementTarget = FileMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.VerticalOffset = 4;
        menu.IsOpen = true;
    }

    private void RecentMenu_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is MenuItem { DataContext: string path } item && !ReferenceEquals(item, sender))
            _vm.OpenRecentCommand.Execute(path);
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)FindResource("AddMenu");
        menu.DataContext = _vm;
        menu.PlacementTarget = AddButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void UpdateMaximizeState()
    {
        var maximized = WindowState == WindowState.Maximized;
        // A maximized chrome-less window overhangs the screen by the resize border; pad it back in.
        RootBorder.Padding = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxIcon.Data = (Geometry)FindResource(maximized ? "Icon.Restore" : "Icon.Maximize");
        MaxButton.SetBinding(AutomationProperties.NameProperty,
            new Binding($"[{(maximized ? "Title_Restore" : "Title_Maximize")}]") { Source = Loc.Instance });
    }

    // ---------------- quick connect ----------------

    private async void QuickBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _vm.MoveQuickSelection(+1);
                e.Handled = true;
                break;
            case Key.Up:
                _vm.MoveQuickSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                await _vm.QuickConnectCommand.ExecuteAsync(null);
                break;
            case Key.Escape:
                _vm.QuickQuery = string.Empty;
                _vm.IsQuickOpen = false;
                Tree.Focus();
                e.Handled = true;
                break;
        }
    }

    private async void QuickResults_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: TreeNodeViewModel node })
        {
            _vm.SelectedQuickResult = node;
            await _vm.QuickConnectCommand.ExecuteAsync(null);
        }
    }

    // ---------------- tree ----------------

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _vm.SelectedNode = e.NewValue as TreeNodeViewModel;

    private async void Tree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject) is { DataContext: TreeNodeViewModel { IsHost: true } node })
        {
            e.Handled = true;
            await _vm.ConnectAsync(node);
        }
    }

    private void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject) is { } item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private async void Tree_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // inline rename handles its own keys
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.F2:
                _vm.RenameCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Delete:
                _vm.DeleteCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter when alt:
                _vm.PropertiesCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                await _vm.ConnectSelectedCommand.ExecuteAsync(null);
                break;
            case Key.Apps:
            case Key.F10 when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                if (Tree.ContextMenu is { } menu)
                {
                    menu.PlacementTarget = Keyboard.FocusedElement as UIElement ?? Tree;
                    menu.IsOpen = true;
                    e.Handled = true;
                }
                break;
        }
    }

    // ---------------- groups ----------------

    private void GroupList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: GroupViewModel group })
        {
            e.Handled = true;
            _vm.ShowGroupCommand.Execute(group);
        }
    }

    private void GroupList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { } item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void GroupList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ICommand? command = e.Key switch
        {
            Key.Enter => _vm.ShowGroupCommand,
            Key.F2 => _vm.EditGroupCommand,
            Key.Delete => _vm.DeleteGroupCommand,
            _ => null,
        };
        if (command is null || _vm.SelectedGroup is not { } group) return;
        e.Handled = true;
        command.Execute(group);
    }

    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox box && box.IsVisible)
        {
            Dispatcher.InvokeAsync(() =>
            {
                box.Focus();
                box.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void RenameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: TreeNodeViewModel node }) return;
        switch (e.Key)
        {
            case Key.Enter:
                _vm.CommitRename(node);
                e.Handled = true;
                FocusNode(node);
                break;
            case Key.Escape:
                MainViewModel.CancelRename(node);
                e.Handled = true;
                FocusNode(node);
                break;
        }
    }

    private void RenameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: TreeNodeViewModel node }) _vm.CommitRename(node);
    }

    private void FocusNode(TreeNodeViewModel node)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (FindContainer(Tree, node) is { } item) item.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Follows the node's parent chain (O(depth)) instead of probing every realized container.</summary>
    private static TreeViewItem? FindContainer(TreeView tree, TreeNodeViewModel node)
    {
        var chain = new Stack<TreeNodeViewModel>();
        for (var n = node; n is not null; n = n.Parent) chain.Push(n);
        ItemsControl parent = tree;
        TreeViewItem? container = null;
        while (chain.Count > 0)
        {
            container = parent.ItemContainerGenerator.ContainerFromItem(chain.Pop()) as TreeViewItem;
            if (container is null) return null;   // not realized (collapsed or virtualized away)
            parent = container;
        }
        return container;
    }

    // ---------------- tabs ----------------

    private void TabStrip_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: SessionTabViewModel tab }) return;
        if (e.ChangedButton == MouseButton.Middle)
        {
            _vm.CloseSessionCommand.Execute(tab);
            e.Handled = true;
            return;
        }
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) is null)
            _vm.ActivateSessionCommand.Execute(tab);
    }

    private void NewSessionButton_Click(object sender, RoutedEventArgs e) => FocusQuickConnect();

    // ---------------- closing ----------------

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed) return;
        e.Cancel = true;
        if (await _vm.CanCloseAsync())
        {
            _closeConfirmed = true;
            await Dispatcher.InvokeAsync(Close);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? from) where T : DependencyObject
    {
        while (from is not null and not T)
            from = from is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(from)
                : LogicalTreeHelper.GetParent(from);
        return from as T;
    }
}
