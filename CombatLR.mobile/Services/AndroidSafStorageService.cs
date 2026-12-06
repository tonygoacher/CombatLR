#if ANDROID
using Android.Content;
using Android.Database;
using Android.Provider;

namespace CombatLR.mobile.Services;

/// <summary>
/// Android Storage Access Framework access to the user's existing
/// Documents/CombatLR directory. The tree URI is persisted by Android so
/// access survives app restarts without MANAGE_EXTERNAL_STORAGE.
/// </summary>
public sealed class AndroidSafStorageService
{
    private const string TreeUriPreferenceKey = "CombatLR.Storage.TreeUri";
    private const string DocumentIdColumn = DocumentsContract.Document.ColumnDocumentId;
    private const string DisplayNameColumn = DocumentsContract.Document.ColumnDisplayName;
    private const string MimeTypeColumn = DocumentsContract.Document.ColumnMimeType;
    private const string SizeColumn = DocumentsContract.Document.ColumnSize;

    public Android.Net.Uri? GetGrantedTreeUri()
    {
        var value = Preferences.Default.Get(TreeUriPreferenceKey, string.Empty);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var uri = Android.Net.Uri.Parse(value);
        var hasGrant = Platform.CurrentActivity?.ContentResolver?
            .PersistedUriPermissions?
            .Any(permission => permission.Uri?.ToString() == value &&
                               permission.IsReadPermission &&
                               permission.IsWritePermission) == true;

        return hasGrant ? uri : null;
    }

    public void StoreGrantedTreeUri(Android.Net.Uri treeUri)
    {
        ArgumentNullException.ThrowIfNull(treeUri);
        Preferences.Default.Set(TreeUriPreferenceKey, treeUri.ToString());
    }

    public void ClearGrantedTreeUri()
    {
        var uri = GetGrantedTreeUri();
        if (uri is not null)
        {
            try
            {
                Platform.CurrentActivity?.ContentResolver?
                    .ReleasePersistableUriPermission(
                        uri,
                        ActivityFlags.GrantReadUriPermission |
                        ActivityFlags.GrantWriteUriPermission);
            }
            catch
            {
                // The grant may already have been revoked in Android settings.
            }
        }

        Preferences.Default.Remove(TreeUriPreferenceKey);
    }

    public Android.Net.Uri GetTreeRootUri(Android.Net.Uri treeUri)
    {
        var documentId = DocumentsContract.GetTreeDocumentId(treeUri);
        return DocumentsContract.BuildDocumentUriUsingTree(treeUri, documentId);
    }

    public string? GetDisplayName(Android.Net.Uri documentUri)
    {
        using var cursor = Query(documentUri, [DisplayNameColumn]);
        return cursor?.MoveToFirst() == true
            ? cursor.GetString(0)
            : null;
    }

    public IReadOnlyList<SafDocument> GetChildren(
        Android.Net.Uri treeUri,
        Android.Net.Uri directoryUri)
    {
        var resolver = GetResolver();
        var directoryId = DocumentsContract.GetDocumentId(directoryUri);
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(
            treeUri,
            directoryId);

        using var cursor = resolver.Query(
            childrenUri,
            [DocumentIdColumn, DisplayNameColumn, MimeTypeColumn],
            null,
            null,
            null);

        var results = new List<SafDocument>();
        if (cursor is null)
            return results;

        int idIndex = cursor.GetColumnIndexOrThrow(DocumentIdColumn);
        int nameIndex = cursor.GetColumnIndexOrThrow(DisplayNameColumn);
        int mimeIndex = cursor.GetColumnIndexOrThrow(MimeTypeColumn);

        while (cursor.MoveToNext())
        {
            var id = cursor.GetString(idIndex);
            var name = cursor.GetString(nameIndex);
            var mime = cursor.GetString(mimeIndex);
            var uri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, id);

            results.Add(new SafDocument(
                name,
                uri,
                mime == DocumentsContract.Document.MimeTypeDir));
        }

        return results;
    }

    public Android.Net.Uri? FindChild(
        Android.Net.Uri treeUri,
        Android.Net.Uri directoryUri,
        string displayName)
    {
        return GetChildren(treeUri, directoryUri)
            .FirstOrDefault(document =>
                string.Equals(document.Name, displayName, StringComparison.Ordinal))
            ?.Uri;
    }

    public long GetLength(Android.Net.Uri documentUri)
    {
        using var cursor = Query(documentUri, [SizeColumn]);
        if (cursor?.MoveToFirst() != true || cursor.IsNull(0))
            throw new IOException($"Could not determine document size: {documentUri}");

        return cursor.GetLong(0);
    }

    public Stream OpenRead(Android.Net.Uri documentUri)
    {
        return GetResolver().OpenInputStream(documentUri)
            ?? throw new IOException($"Could not open document: {documentUri}");
    }

    public Stream OpenWrite(Android.Net.Uri documentUri)
    {
        return GetResolver().OpenOutputStream(documentUri, "wt")
            ?? throw new IOException($"Could not write document: {documentUri}");
    }

    public Android.Net.Uri CreateDirectory(
        Android.Net.Uri parentUri,
        string name)
    {
        return DocumentsContract.CreateDocument(
            GetResolver(),
            parentUri,
            DocumentsContract.Document.MimeTypeDir,
            name)
            ?? throw new IOException($"Could not create directory: {name}");
    }

    public Android.Net.Uri GetOrCreateDirectory(
        Android.Net.Uri treeUri,
        Android.Net.Uri parentUri,
        string name)
    {
        var existing = FindChild(treeUri, parentUri, name);
        if (existing is not null)
        {
            var document = GetChildren(treeUri, parentUri)
                .First(item => item.Uri.ToString() == existing.ToString());
            if (!document.IsDirectory)
                throw new IOException($"A file named {name} already exists where a folder is required.");
            return existing;
        }

        return CreateDirectory(parentUri, name);
    }

    public Android.Net.Uri CreateFile(
        Android.Net.Uri parentUri,
        string mimeType,
        string name)
    {
        return DocumentsContract.CreateDocument(
            GetResolver(),
            parentUri,
            mimeType,
            name)
            ?? throw new IOException($"Could not create file: {name}");
    }

    public Android.Net.Uri Rename(
        Android.Net.Uri documentUri,
        string newName)
    {
        return DocumentsContract.RenameDocument(
            GetResolver(),
            documentUri,
            newName)
            ?? throw new IOException($"Could not rename document to: {newName}");
    }

    public bool Delete(Android.Net.Uri documentUri)
    {
        return DocumentsContract.DeleteDocument(GetResolver(), documentUri);
    }

    private ICursor? Query(Android.Net.Uri uri, string[] projection)
    {
        return GetResolver().Query(uri, projection, null, null, null);
    }

    private static ContentResolver GetResolver()
    {
        return Platform.CurrentActivity?.ContentResolver
            ?? throw new InvalidOperationException("Android content resolver is unavailable.");
    }
}

public sealed record SafDocument(
    string Name,
    Android.Net.Uri Uri,
    bool IsDirectory);

#endif
