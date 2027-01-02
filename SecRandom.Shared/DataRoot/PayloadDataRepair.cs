using System.Security.Cryptography;

namespace SecRandom.Shared.DataRoot;

/// <summary>Only a fully copied, verified tree may become visible at the stable data path.</summary>
internal static class PayloadDataRepair
{
    // A different timestamp, version number or file size alone cannot identify the user's working copy.
    internal static bool HasSameData(string left, string right)
    {
        try
        {
            var files = IndexFiles(left);
            var other = IndexFiles(right);
            if (files.Count == 0 || files.Count != other.Count) return false;
            foreach (var (name, file) in files)
            {
                if (!other.TryGetValue(name, out var candidate) || file.Length != candidate.Length) return false;
                using var first = file.OpenRead();
                using var second = candidate.OpenRead();
                if (!SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second))) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private static Dictionary<string, FileInfo> IndexFiles(string root)
    {
        RejectLink(root);
        var files = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
        var current = DataStorageLayout.IsCurrent(root);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(entry.FullName);
                if (entry is DirectoryInfo child)
                {
                    pending.Push(child);
                    continue;
                }
                var path = Path.GetRelativePath(root, entry.FullName);
                if (!DataRootPaths.IsPortableDataFile(path)) continue;
                var key = current ? path : DataStorageLayout.MapLegacyPath(path);
                if (!files.TryAdd(key, (FileInfo)entry)) throw new InvalidDataException(path);
            }
        }
        if (current && File.ReadAllText(Path.Combine(root, "database", "layout-v1")) != "1")
            throw new InvalidDataException(root);
        return files;
    }

    internal static void Commit(DesktopDataRootResolution plan, DesktopDataRootOptions options,
        bool allowBackup, bool writeAnchor)
    {
        var target = plan.DataRoot;
        var source = plan.SourceRoot;
        var id = Guid.NewGuid().ToString("N");
        var staging = target + ".migrating-" + id;
        var backup = target + ".previous-" + id;
        var backedUp = false;
        var published = false;
        try
        {
            var repairing = plan.PayloadDataRootToRepair != null;
            // A package copy can still refer to an identical payload by its old absolute path.
            // Never rewrite the live tree. Only publish a replacement when references actually changed.
            if (repairing || (plan.DuplicatePayloadRoots.Count > 0 && options.RewriteStaging != null))
            {
                if (repairing && (DataRootPaths.IsSameOrNested(source, target) || DataRootPaths.IsSameOrNested(target, source)))
                    throw new IOException(source);

                CopyVerified(source, staging);
                if (!DataRootPaths.HasPortableFiles(staging))
                    throw new IOException(source);
                // Validate and upgrade the private copy before replacing a possibly populated destination.
                DataStorageLayout.Prepare(staging);
                if (repairing) options.RewriteStaging?.Invoke(staging, source, target);
                var rewritten = false;
                foreach (var duplicate in plan.DuplicatePayloadRoots)
                    rewritten |= options.RewriteStaging?.Invoke(staging, duplicate, target) > 0;
                if (repairing || rewritten)
                {
                    if (Directory.Exists(target))
                    {
                        RejectLink(target);
                        if (repairing && !allowBackup && DataRootPaths.HasPortableFiles(target))
                            throw new IOException(target);
                        Directory.Move(target, backup);
                        backedUp = true;
                    }
                    Directory.Move(staging, target);
                    published = true;
                }
            }

            if (!DataRootPaths.TryVerifyWritable(target, out var error))
                throw new IOException(error);
            if (!published)
                DataStorageLayout.Prepare(target);
            if (writeAnchor)
                DataRootAnchorStore.Write(plan.AnchorPath, new DataRootAnchor
                {
                    Mode = plan.Mode.ToStorageValue(), DataRoot = target, PackageKind = plan.PackageKind
                });
        }
        catch
        {
            if (published)
                Directory.Move(target, staging);
            if (backedUp)
                Directory.Move(backup, target);
            throw;
        }
        finally
        {
            // Only remove this attempt's private copy. Backups remain outside the candidate paths.
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // The anchor is the commit point. A failure to retire the old name must never undo a committed copy.
        if (!writeAnchor) return;
        if (plan.IsPortablePackage && plan.PayloadDataRootToRepair is { } migrated)
            ArchiveSource(migrated);
        foreach (var duplicate in plan.DuplicatePayloadRoots)
            ArchiveSource(duplicate);
    }

    private static void ArchiveSource(string source)
    {
        try
        {
            RejectLink(source);
            Directory.Move(source, source + ".migrated-" + Guid.NewGuid().ToString("N"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only payload stays in place. The saved package anchor still wins on the next boot.
        }
    }

    private static void CopyVerified(string source, string target)
    {
        RejectLink(source);
        Directory.CreateDirectory(target);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            RejectLink(entry);
            var destination = Path.Combine(target, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                CopyVerified(entry, destination);
                continue;
            }

            using var input = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.Read);
            File.Copy(entry, destination);
            using var copy = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(copy)))
                throw new IOException(entry);
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(path);
    }
}
