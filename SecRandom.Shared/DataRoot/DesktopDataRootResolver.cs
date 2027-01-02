namespace SecRandom.Shared.DataRoot;

/// <summary>
///     Resolution order for the desktop data root:
///     <c>--data-root</c> → <c>SECRANDOM_DATA_ROOT</c> → anchor → legacy claim → mode default.
///     A legacy location is only claimed while the new default is empty, so an upgrade never silently starts
///     from an empty directory while the user's data still sits somewhere else.
/// </summary>
public static class DesktopDataRootResolver
{
    public static DesktopDataRootResolution Resolve(DesktopDataRootOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var appDirectory = Path.GetFullPath(options.AppDirectory ?? AppContext.BaseDirectory);
        var packageRoot = ResolvePackageRoot(appDirectory, options.PackageRoot);
        var packageKind = options.PackageKind ?? DataRootPaths.ReadPackageKind(appDirectory);
        var isPortable = DataRootPaths.IsPortablePackageLayout(packageRoot, appDirectory)
                         && DataRootPaths.IsPortablePackageKind(packageKind);

        var anchorPath = options.AnchorPath ?? DataRootPaths.GetAnchorPath(packageRoot, isPortable);
        var standardDataRoot = Path.GetFullPath(options.StandardDataRoot ?? DataRootPaths.GetStandardDataRoot());
        var packageDataRoot = Path.Combine(packageRoot, DataRootPaths.DataDirectoryName);
        var defaultMode = isPortable || options.IsDevelopmentBuild
            ? DataRootMode.Package
            : DataRootMode.Standard;
        var defaultRoot = defaultMode == DataRootMode.Package ? packageDataRoot : standardDataRoot;

        var payloads = DataRootPaths.EnumeratePayloadDirectories(packageRoot)
            .Where(directory => !isPortable || (!File.Exists(Path.Combine(directory, ".partial"))
                && DataRootPaths.IsPortablePackageKind(DataRootPaths.ReadPackageKind(directory))))
            .ToArray();
        var payloadDataRoots = payloads
            .Select(directory => Path.Combine(directory, DataRootPaths.DataDirectoryName))
            .Where(directory => isPortable ? DataRootPaths.HasPortableFiles(directory) : DataRootPaths.HasData(directory))
            .ToArray();

        var others = new List<string>();
        void RememberOther(string? candidate, string currentRoot)
        {
            if (string.IsNullOrWhiteSpace(candidate)
                || !DataRootPaths.HasData(candidate)
                || DataRootPaths.PathEquals(candidate, currentRoot)
                || others.Any(existing => DataRootPaths.PathEquals(existing, candidate)))
                return;

            others.Add(Path.GetFullPath(candidate));
        }

        if (!string.IsNullOrWhiteSpace(options.CommandLineDataRoot))
        {
            var root = Path.GetFullPath(options.CommandLineDataRoot);
            RememberOther(packageDataRoot, root);
            RememberOther(standardDataRoot, root);
            foreach (var payloadRoot in payloadDataRoots)
                RememberOther(payloadRoot, root);
            return Build(root, DataRootMode.Custom, DataRootSource.CommandLine, needsNotice: false);
        }

        if (!string.IsNullOrWhiteSpace(options.EnvironmentDataRoot))
        {
            var root = Path.GetFullPath(options.EnvironmentDataRoot);
            RememberOther(packageDataRoot, root);
            RememberOther(standardDataRoot, root);
            foreach (var payloadRoot in payloadDataRoots)
                RememberOther(payloadRoot, root);
            return Build(root, DataRootMode.Custom, DataRootSource.Environment, needsNotice: false);
        }

        var anchorResult = DataRootAnchorStore.Read(anchorPath);
        if (isPortable)
            return ResolvePortable(anchorResult.Anchor);

        if (anchorResult is { Status: DataRootAnchorStatus.Valid, Anchor: { } anchor })
        {
            var root = Path.GetFullPath(anchor.DataRoot);
            RememberOther(packageDataRoot, root);
            RememberOther(standardDataRoot, root);
            foreach (var payloadRoot in payloadDataRoots)
                RememberOther(payloadRoot, root);

            return Build(
                root,
                DataRootModeExtensions.Parse(anchor.Mode),
                DataRootSource.Anchor,
                needsNotice: IsUnprotectedLayout(root));
        }

        // No anchor: claim the first location that actually holds data, newest expectations first.
        if (options.IsDevelopmentBuild)
        {
            if (DataRootPaths.HasData(packageDataRoot))
            {
                RememberOther(standardDataRoot, packageDataRoot);
                foreach (var payloadRoot in payloadDataRoots)
                    RememberOther(payloadRoot, packageDataRoot);
                return Build(packageDataRoot, DataRootMode.Package, DataRootSource.ModeDefault, needsNotice: false);
            }

            if (payloadDataRoots.Length > 0)
            {
                foreach (var payloadRoot in payloadDataRoots)
                    RememberOther(payloadRoot, packageDataRoot);
                return Build(
                    packageDataRoot,
                    DataRootMode.Package,
                    DataRootSource.RepairedPayload,
                    needsNotice: false,
                    payloadDataRootToRepair: payloadDataRoots[0]);
            }

            RememberOther(standardDataRoot, packageDataRoot);
            return Build(packageDataRoot, DataRootMode.Package, DataRootSource.ModeDefault, needsNotice: false);
        }

        if (DataRootPaths.HasData(standardDataRoot))
        {
            RememberOther(packageDataRoot, standardDataRoot);
            foreach (var payloadRoot in payloadDataRoots)
                RememberOther(payloadRoot, standardDataRoot);
            return Build(standardDataRoot, DataRootMode.Standard, DataRootSource.ModeDefault, needsNotice: false);
        }

        if (DataRootPaths.HasData(packageDataRoot))
        {
            RememberOther(standardDataRoot, packageDataRoot);
            foreach (var payloadRoot in payloadDataRoots)
                RememberOther(payloadRoot, packageDataRoot);
            return Build(
                packageDataRoot,
                DataRootMode.Package,
                DataRootSource.Legacy,
                needsNotice: true);
        }

        if (payloadDataRoots.Length > 0)
        {
            foreach (var payloadRoot in payloadDataRoots)
                RememberOther(payloadRoot, packageDataRoot);
            return Build(
                packageDataRoot,
                DataRootMode.Package,
                DataRootSource.RepairedPayload,
                needsNotice: true,
                payloadDataRootToRepair: payloadDataRoots[0]);
        }

        RememberOther(packageDataRoot, standardDataRoot);
        return Build(standardDataRoot, DataRootMode.Standard, DataRootSource.ModeDefault, needsNotice: false);

        DesktopDataRootResolution ResolvePortable(DataRootAnchor? current)
        {
            var candidates = new List<(string Root, DataRootMode Mode)>();
            var hasPackageData = DataRootPaths.HasPortableFiles(packageDataRoot);
            bool IsPayload(string root) => payloadDataRoots.Any(path => DataRootPaths.PathEquals(path, root));
            void Add(string root, DataRootMode mode)
            {
                if (!candidates.Any(entry => DataRootPaths.PathEquals(entry.Root, root)))
                    candidates.Add((root, mode));
            }

            // The stable anchor wins after a completed migration, even while rollback copies exist.
            if (current is not null)
            {
                var mode = DataRootModeExtensions.Parse(current.Mode);
                if (mode != DataRootMode.Package && !IsPayload(current.DataRoot))
                    Add(current.DataRoot, mode);
                else if (IsPayload(current.DataRoot))
                    Add(current.DataRoot, DataRootMode.Package);
                else if (!hasPackageData && DataRootPaths.HasPortableFiles(current.DataRoot))
                    Add(current.DataRoot, DataRootMode.Package);
                else if (hasPackageData)
                    Add(packageDataRoot, DataRootMode.Package);
            }

            if (candidates.Count == 0)
            {
                if (hasPackageData)
                    Add(packageDataRoot, DataRootMode.Package);
                foreach (var root in payloadDataRoots)
                    Add(root, DataRootMode.Package);

                // Affected builds wrote the anchor beside the executable, not beside the launcher.
                // Never adopt the installed app's profile just because it happens to exist.
                foreach (var directory in payloads)
                {
                    var old = DataRootAnchorStore.Read(Path.Combine(directory, DataRootPaths.AnchorFileName)).Anchor;
                    if (old is null || !DataRootPaths.HasPortableFiles(old.DataRoot))
                        continue;
                    var mode = DataRootModeExtensions.Parse(old.Mode);
                    if (mode != DataRootMode.Package && !payloads.Any(p => DataRootPaths.IsSameOrNested(p, old.DataRoot)))
                        Add(old.DataRoot, mode);
                }
            }
            else if (IsPayload(candidates[0].Root) && hasPackageData)
            {
                // Older interrupted copies could leave a populated but incomplete destination.
                Add(packageDataRoot, DataRootMode.Package);
            }

            if (candidates.Count == 0)
                Add(packageDataRoot, DataRootMode.Package);

            DesktopDataRootResolution Plan((string Root, DataRootMode Mode) candidate)
            {
                var repair = IsPayload(candidate.Root);
                var root = repair ? packageDataRoot : candidate.Root;
                others.Clear();
                RememberOther(packageDataRoot, root);
                RememberOther(standardDataRoot, root);
                foreach (var path in payloadDataRoots)
                    RememberOther(path, root);
                foreach (var other in candidates)
                    RememberOther(other.Root, root);
                var source = repair ? DataRootSource.RepairedPayload
                    : current != null ? DataRootSource.Anchor
                    : candidate.Mode == DataRootMode.Package ? DataRootSource.ModeDefault : DataRootSource.Legacy;
                return Build(root, candidate.Mode, source, IsUnprotectedLayout(root), repair ? candidate.Root : null);
            }

            // Only collapse copies inside this package. An external location is a separate user preference.
            if (candidates.Count > 1 && candidates.All(c => c.Mode == DataRootMode.Package))
            {
                var preferred = hasPackageData ? packageDataRoot : candidates[0].Root;
                var copies = candidates.Where(c => !DataRootPaths.PathEquals(c.Root, preferred))
                    .Select(c => c.Root).ToArray();
                if (copies.Length > 0 && copies.All(path => IsPayload(path) && PayloadDataRepair.HasSameData(preferred, path)))
                    return Plan((preferred, DataRootMode.Package)) with { DuplicatePayloadRoots = copies };
            }

            return candidates.Count == 1 ? Plan(candidates[0])
                : Build(packageDataRoot, DataRootMode.Package, DataRootSource.Unknown, false) with
                {
                    Choices = candidates.Select(Plan).ToArray()
                };
        }

        DesktopDataRootResolution Build(
            string root,
            DataRootMode mode,
            DataRootSource source,
            bool needsNotice,
            string? payloadDataRootToRepair = null)
        {
            return new DesktopDataRootResolution
            {
                AppDirectory = appDirectory,
                PackageRoot = packageRoot,
                IsPortablePackage = isPortable,
                Mode = mode,
                Source = source,
                DataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                AnchorPath = Path.GetFullPath(anchorPath),
                PackageKind = packageKind,
                PayloadDataRootToRepair = payloadDataRootToRepair,
                OtherDataRoots = others.ToArray(),
                NeedsMigrationNotice = needsNotice
            };
        }

        bool IsUnprotectedLayout(string root)
        {
            // A root inside the running payload is replaced by the next update, no matter the mode.
            return DataRootPaths.IsSameOrNested(appDirectory, root);
        }
    }

    /// <summary>Same package-root rule the rest of the app uses: portable layout wins over the executable folder.</summary>
    public static string ResolvePackageRoot(string appDirectory, string? configuredPackageRoot)
    {
        if (DataRootPaths.IsPortablePackageLayout(configuredPackageRoot!, appDirectory))
            return Path.GetFullPath(configuredPackageRoot!);

        var parent = Directory.GetParent(DataRootPaths.Normalize(appDirectory))?.FullName;
        return DataRootPaths.IsPortablePackageLayout(parent!, appDirectory)
            ? Path.GetFullPath(parent!)
            : Path.GetFullPath(appDirectory);
    }
}
