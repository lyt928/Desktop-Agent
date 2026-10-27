namespace DesktopAgent.Features.FileOrganization;

internal sealed record StorageWebCategory(string Id, string Name);
internal sealed record StorageWebItem(string Id, string Name, string Path, string Kind,
    bool Accessible, string Reason, string Classes, string? Modified, long? Size, bool CanOpen);
internal sealed record StorageWebRelink(string Summary, string Target);
internal sealed record StorageWebModel(string Type, string? Category, StorageWebCategory[] Categories,
    string Format, string? Sort, string? Folder, int Total, int Page, int Pages,
    StorageWebItem[] Items, StorageWebItem? Selected, string Status, string Scope,
    bool Busy, bool CanMutate, bool CanCancel, bool CanAccept, bool HasPending,
    string? Popup, StorageWebItem? Managed, string? ManagedCategory, string? Confirmation,
    StorageWebRelink? Relink, bool Motion, string[] SelectedIds, string SelectionScope, StorageWebItem[] RemovalPreview);
