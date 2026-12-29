namespace Conduit.Server.Access;

/// <summary>What a group may do in a folder and everything below it. Higher includes lower.</summary>
internal enum AccessLevel { Connect = 1, Edit = 2, Manage = 3 }

internal sealed record FolderGrant(Guid FolderId, Guid GroupId, AccessLevel Level);
