using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Windows;

internal sealed class WindowsRemovableStorageBindingMarker : IRemovableStorageBindingMarker
{
    public string FileName => ".SecRandom.safety.key";

    public bool TryHide(string path) => TryHide(path, File.GetAttributes, File.SetAttributes);

    internal static bool TryHide(
        string path,
        Func<string, FileAttributes> getAttributes,
        Action<string, FileAttributes> setAttributes)
    {
        try
        {
            setAttributes(path, getAttributes(path) | FileAttributes.Hidden | FileAttributes.System);
            return true;
        }
        catch (Exception exception) when (IsAttributeFailure(exception))
        {
            try
            {
                // Some removable filesystems reject the System bit while still supporting Hidden.
                setAttributes(path, getAttributes(path) | FileAttributes.Hidden);
                return true;
            }
            catch (Exception fallbackException) when (IsAttributeFailure(fallbackException))
            {
                return false;
            }
        }
    }

    private static bool IsAttributeFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
