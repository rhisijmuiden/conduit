using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Sharing;

namespace Conduit.App.ViewModels;

/// <summary>One changed setting, ready to show. <see cref="Before"/> is null when there is no old value.</summary>
public sealed record UpdateFieldRow(string Label, string? Before, string? After);

/// <summary>One changed folder or host. All texts come from the file, so they are cleaned for display.</summary>
public sealed class UpdateChangeRow
{
    public UpdateChangeRow(NodeChange change)
    {
        NeedsReview = change.NeedsReview;
        IsFolder = change.IsFolder;
        Name = change is { IsFolder: true, Name.Length: 0 } ? Loc.Get("Tree_Root") : DisplayText.Clean(change.Name);
        Path = string.Join(" / ", change.Path.Select(p => DisplayText.Clean(p)));
        Kind = change.Kind;
        KindText = change.Kind switch
        {
            NodeChangeKind.Added => Loc.Get("Update_KindAdded"),
            NodeChangeKind.Removed => Loc.Get("Update_KindRemoved"),
            NodeChangeKind.Affected => Loc.Get("Update_KindAffected"),
            _ => Loc.Get("Update_KindUpdated"),
        };
        Fields = change.Fields.Select(ToRow).ToList();
        if (change.StoredCredentials.Count > 0)
            WarningText = Loc.Format("Update_WarnCredential", string.Join(", ", change.StoredCredentials.Select(c => DisplayText.Clean(c))));
        else if (change.ExposesDrives)
            WarningText = Loc.Get("Update_WarnDrives");
        else if (change.NeedsReview)
            WarningText = Loc.Get("Update_WarnTyped");
    }

    public UpdateChangeRow(CredentialRename rename)
    {
        IsCredential = true;
        NeedsReview = rename.NeedsReview;
        if (rename.NeedsReview) WarningText = Loc.Get("Update_WarnRenamed");
        Name = DisplayText.Clean(rename.Before);
        Path = string.Empty;
        Kind = NodeChangeKind.Updated;
        KindText = Loc.Get("Update_KindUpdated");
        Fields = [new UpdateFieldRow(Loc.Get("Update_FieldName"), Name, DisplayText.Clean(rename.After))];
    }

    public UpdateChangeRow(GroupChange change)
    {
        IsGroup = true;
        Name = DisplayText.Clean(change.Name);
        Path = string.Empty;
        Kind = change.Kind;
        KindText = Loc.Get(change.Kind switch
        {
            NodeChangeKind.Added => "Update_KindAdded",
            NodeChangeKind.Removed => "Update_KindRemoved",
            _ => "Update_KindUpdated",
        });
        var fields = new List<UpdateFieldRow>();
        if (change.OldName is { } old && old != change.Name)
            fields.Add(new UpdateFieldRow(Loc.Get("Update_FieldName"), DisplayText.Clean(old), Name));
        if (change.Before is null || change.After is null || !change.Before.SequenceEqual(change.After))
            fields.Add(new UpdateFieldRow(Loc.Get("Update_FieldGroupHosts"), Names(change.Before), Names(change.After)));
        Fields = fields;

        static string? Names(IReadOnlyList<string>? names) => names is null ? null
            : names.Count == 0 ? Loc.Get("Update_ValueNone")
            : DisplayText.Clean(string.Join(", ", names.Select(n => DisplayText.Clean(n))), 1000);
    }

    public bool NeedsReview { get; }

    public bool IsCredential { get; }

    public bool IsGroup { get; }

    public bool IsFolder { get; }

    public string Name { get; }

    public string Path { get; }

    public NodeChangeKind Kind { get; }

    public string KindText { get; }

    public string? WarningText { get; }

    public IReadOnlyList<UpdateFieldRow> Fields { get; }

    private static UpdateFieldRow ToRow(FieldChange f) => new(
        f.Field switch
        {
            ChangedField.Name => Loc.Get("Update_FieldName"),
            ChangedField.Folder => Loc.Get("Update_FieldFolder"),
            ChangedField.Destination => Loc.Get("Update_FieldDestination"),
            ChangedField.Protocol => Loc.Get("Update_FieldProtocol"),
            ChangedField.Credential => Loc.Get("Update_FieldCredential"),
            ChangedField.Gateway => Loc.Get("Update_FieldGateway"),
            ChangedField.GatewayCredential => Loc.Get("Update_FieldGatewayCredential"),
            ChangedField.GatewayBypass => Loc.Get("Update_FieldGatewayBypass"),
            ChangedField.Clipboard => Loc.Get("Update_FieldClipboard"),
            ChangedField.LocalDrives => Loc.Get("Update_FieldLocalDrives"),
            _ => Loc.Get("Update_FieldOther"),
        },
        ToText(f.Before), ToText(f.After));

    private static string? ToText(ChangeValue? value) => value is not { } v ? null : v.Kind switch
    {
        ChangeValueKind.Text => DisplayText.Clean(v.Text, 1000),
        ChangeValueKind.Inherit => Loc.Get("Update_ValueInherit"),
        ChangeValueKind.Ask => Loc.Get("Update_ValueAsk"),
        ChangeValueKind.OnNode => Loc.Get("Update_ValueOnNode"),
        ChangeValueKind.Off => Loc.Get("Update_ValueOff"),
        ChangeValueKind.On => Loc.Get("Update_ValueOn"),
        _ => Loc.Get("Update_ValueNotSet"),
    };
}

/// <summary>
/// Overview before "update from master file". When stored credentials would go somewhere new, the update can only be
/// applied after the user confirmed that these changes are right.
/// </summary>
public sealed partial class UpdateOverviewViewModel : ObservableObject
{
    public UpdateOverviewViewModel(UpdatePreview preview, string fileName)
    {
        var t = preview.Totals;
        FileName = fileName;
        SummaryText = Loc.Format("Update_Summary", t.Added, t.Updated, t.Removed);
        ReviewCount = preview.ReviewCount;
        Changes = preview.Changes.Select(c => new UpdateChangeRow(c))
            .Concat(preview.Groups.Select(g => new UpdateChangeRow(g)))
            .Concat(preview.RenamedCredentials.Select(r => new UpdateChangeRow(r)))
            .OrderBy(c => c.NeedsReview ? 0 : 1).ToList();   // stable sort
    }

    /// <summary>Changes of a connection server instead of a master file.</summary>
    public static UpdateOverviewViewModel ForServer(UpdatePreview preview, string serverName) =>
        new(preview, serverName) { TitleKey = "Update_ServerTitle", ChangesNameKey = "Update_ServerChangesName" };

    private string TitleKey { get; init; } = "Import_Title";

    private string ChangesNameKey { get; init; } = "Update_ChangesName";

    public string Title => Loc.Get(TitleKey);

    public string ChangesName => Loc.Get(ChangesNameKey);

    /// <summary>Name of the master file or the server.</summary>
    public string FileName { get; }

    public string SummaryText { get; }

    public int ReviewCount { get; }

    public bool NeedsReview => ReviewCount > 0;

    public string ReviewText => Loc.Plural("Update_Review", ReviewCount);

    public IReadOnlyList<UpdateChangeRow> Changes { get; }

    public bool HasChanges => Changes.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    private bool _isReviewed;

    public bool CanApply => !NeedsReview || IsReviewed;
}
