using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.Core.Model;

namespace Conduit.App.ViewModels;

/// <summary>A connection that can be ticked in the group dialog.</summary>
public sealed partial class GroupChoice(HostEntry host, string path, bool isChecked) : ObservableObject
{
    public Guid Id => host.Id;

    public string Name => host.Name;

    public Protocol Protocol => host.Protocol;

    /// <summary>Folders above the host: two customers can both have a "sql01".</summary>
    public string Path => path;

    [ObservableProperty]
    private bool _isChecked = isChecked;

    public bool Matches(string query) =>
        Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || host.Address.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || path.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>New or existing group: its name and which connections are in it. The model only changes in <see cref="Apply"/>.</summary>
public sealed partial class GroupEditViewModel : ObservableObject
{
    private readonly ConnectionGroup _group;
    private readonly List<GroupChoice> _choices = [];
    private bool _validated;

    /// <param name="preselected">Hosts that are ticked besides the ones already in the group.</param>
    public GroupEditViewModel(ConnectionDocument doc, ConnectionGroup group, bool isNew, IEnumerable<Guid>? preselected = null)
    {
        _group = group;
        IsNew = isNew;
        _name = group.Name;
        var ticked = group.HostIds.Concat(preselected ?? []).ToHashSet();
        AddFolder(doc.Root, string.Empty);
        _visibleChoices = _choices;

        void AddFolder(Folder folder, string path)
        {
            foreach (var child in folder.Folders)
                AddFolder(child, path.Length == 0 ? child.Name : $"{path} / {child.Name}");
            foreach (var host in folder.Hosts)
            {
                var choice = new GroupChoice(host, path, ticked.Contains(host.Id));
                choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CountText));
                _choices.Add(choice);
            }
        }
    }

    public bool IsNew { get; }

    public string TitleText => Loc.Get(IsNew ? "Group_NewTitle" : "Group_EditTitle");

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVisibleChoices))]
    private IReadOnlyList<GroupChoice> _visibleChoices;

    [ObservableProperty]
    private string? _errorText;

    public bool HasVisibleChoices => VisibleChoices.Count > 0;

    public string CountText => Loc.Plural("Group_Selected", _choices.Count(c => c.IsChecked));

    partial void OnQueryChanged(string value)
    {
        var q = value.Trim();
        VisibleChoices = q.Length == 0 ? _choices : _choices.Where(c => c.Matches(q)).ToList();
    }

    partial void OnNameChanged(string value)
    {
        if (_validated) Validate();
    }

    private bool Validate()
    {
        _validated = true;
        ErrorText = string.IsNullOrWhiteSpace(Name) ? Loc.Get("Group_ErrorName") : null;
        return ErrorText is null;
    }

    /// <summary>Writes the changes to the group. False = something is missing, see <see cref="ErrorText"/>.</summary>
    public bool Apply()
    {
        if (!Validate()) return false;
        _group.Name = Name.Trim();
        // Existing order first. Ids that are not in the file now are left alone.
        var unticked = _choices.Where(c => !c.IsChecked).Select(c => c.Id).ToHashSet();
        _group.HostIds = _group.HostIds.Where(id => !unticked.Contains(id))
            .Concat(_choices.Where(c => c.IsChecked).Select(c => c.Id)).Distinct().ToList();
        return true;
    }
}
