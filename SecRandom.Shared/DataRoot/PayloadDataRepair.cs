using System.Security.Cryptography;

namespace SecRandom.Shared.DataRoot;

/// <summary>Only a fully copied, verified tree may become visible at the stable data path.</summary>
internal static class PayloadDataRepair
{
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
            if (plan.PayloadDataRootToRepair != null)
            {
                if (DataRootPaths.IsSameOrNested(source, target) || DataRootPaths.IsSameOrNested(target, source))
                    throw new IOException(source);

                CopyVerified(source, staging);
                if (!DataRootPaths.HasPortableFiles(staging))
                    throw new IOException(source);
                options.RewriteStaging?.Invoke(staging, source, target);
                if (Directory.Exists(target))
                {
                    RejectLink(target);
                    if (!allowBackup && DataRootPaths.HasPortableFiles(target))
                        throw new IOException(target);
                    Directory.Move(target, backup);
                    backedUp = true;
                }
                Directory.Move(staging, target);
                published = true;
            }

            if (!DataRootPaths.TryVerifyWritable(target, out var error))
                throw new IOException(error);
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
            // Leave the old payload intact for rollback. Orphan staging trees are never adoption candidates.
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
