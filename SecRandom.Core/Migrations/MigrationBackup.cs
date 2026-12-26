using SecRandom.Core.Helpers;

namespace SecRandom.Core.Migrations;

internal static class MigrationBackup
{
    // 同名副本内容一致才复用。返回实际路径，让 SQLite 日志与主文件使用同一个编号。
    internal static string? MoveToBackup(string source, string backup)
    {
        if (!File.Exists(source))
            return null;

        var destination = backup;
        if (File.Exists(backup))
        {
            if (FilesEqual(source, backup))
            {
                File.Delete(source);
                return backup;
            }

            for (var index = 1; ; index++)
            {
                var alternate = $"{backup}.{index}";
                if (!File.Exists(alternate))
                {
                    destination = alternate;
                    break;
                }
            }
        }

        File.Move(source, destination);
        return destination;
    }

    private static bool FilesEqual(string left, string right)
    {
        var leftInfo = new FileInfo(left);
        var rightInfo = new FileInfo(right);
        if (leftInfo.Length != rightInfo.Length)
            return false;

        using var leftStream = SharedFileReader.OpenRead(left);
        using var rightStream = SharedFileReader.OpenRead(right);
        var leftBuffer = new byte[81920];
        var rightBuffer = new byte[leftBuffer.Length];
        int leftRead;
        while ((leftRead = leftStream.Read(leftBuffer, 0, leftBuffer.Length)) > 0)
        {
            if (rightStream.Read(rightBuffer, 0, leftRead) != leftRead ||
                !leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, leftRead)))
                return false;
        }

        return rightStream.ReadByte() == -1;
    }
}
