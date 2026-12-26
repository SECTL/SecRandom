using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Helpers;
using SecRandom.Shared.Abstraction;

namespace SecRandom.Core.Services;

public static partial class CoreRuntimeServiceCollectionExtensions
{
    private sealed class FileConfigService(ILogger<FileConfigService> logger) : ConfigServiceBase
    {
        // Windows 可能拒绝替换仍有读句柄的文件。重试期间也不能让旧快照覆盖后续保存。
        private readonly Lock _fileGate = new();

        public override bool IsConfigExists<T>(T fallback)
        {
            var filePath = fallback.ConfigFilePath;
            logger.LogInformation("Checking config file existence: {Path}", filePath);
            return File.Exists(filePath);
        }

        public override T LoadConfig<T>(T fallback)
        {
            lock (_fileGate)
                return LoadConfigCore(fallback);
        }

        private T LoadConfigCore<T>(T fallback) where T : ConfigBase
        {
            var filePath = fallback.ConfigFilePath;
            logger.LogInformation("Loading config file: {Path}", filePath);
            try
            {
                var json = SharedFileReader.ReadAllText(filePath);
                if (!IsPlainJsonObject(json))
                    return ConfigReadGuard.MarkFailed(fallback);

                var loaded = JsonSerializer.Deserialize<T>(json, JsonOptions) ?? ConfigReadGuard.MarkFailed(fallback);
                ApplyProfileName(loaded, fallback);
                return loaded;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                SaveConfig(fallback);
                return fallback;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unable to load config file, using fallback without rewriting: {Path}", filePath);
                return ConfigReadGuard.MarkFailed(fallback);
            }
        }

        public override void SaveConfig<T>(T config)
        {
            ConfigReadGuard.EnsureWritable(config);
            var filePath = config.ConfigFilePath;
            logger.LogInformation("Saving config file: {Path}", filePath);
            lock (_fileGate)
            {
                EnsureDirectory(filePath);
                var temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(temporaryPath, JsonSerializer.Serialize(config, JsonOptions));
                    ReplaceConfigFile(temporaryPath, filePath);
                }
                catch
                {
                    TryDeleteTemporaryFile(temporaryPath);
                    throw;
                }
            }
        }

        private static void ReplaceConfigFile(string temporaryPath, string filePath)
        {
            // 仅对 Windows 上可能由短暂占用引起的拒绝访问、共享冲突和锁冲突做有限重试。
            ReadOnlySpan<int> delaysMs = [10, 20, 40];
            for (var retry = 0; ; retry++)
            {
                try
                {
                    File.Move(temporaryPath, filePath, overwrite: true);
                    return;
                }
                catch (Exception ex) when (OperatingSystem.IsWindows() && retry < delaysMs.Length &&
                    (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 0xffff) is 32 or 33))
                {
                    Thread.Sleep(delaysMs[retry]);
                }
            }
        }

        private void TryDeleteTemporaryFile(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "无法清理配置临时文件 {Path}", path);
            }
        }

        public override void DeleteConfig<T>(T config)
        {
            var filePath = config.ConfigFilePath;
            logger.LogInformation("Deleting config file: {Path}", filePath);
            lock (_fileGate)
            {
                if (File.Exists(filePath))
                    File.Delete(filePath);
            }
        }

        private static bool IsPlainJsonObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return false;

            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                return root.ValueKind == JsonValueKind.Object
                       && root.EnumerateObject().Any()
                       && !IsEncryptedEnvelope(root);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsEncryptedEnvelope(JsonElement root)
        {
            return root.TryGetProperty("version", out _)
                   && root.TryGetProperty("nonce", out _)
                   && root.TryGetProperty("tag", out _)
                   && root.TryGetProperty("ciphertext", out _);
        }

        private static void ApplyProfileName<T>(T loaded, T fallback) where T : ConfigBase
        {
            if (loaded is ProfileConfigBase loadedProfile && fallback is ProfileConfigBase fallbackProfile)
                loadedProfile.Name = fallbackProfile.Name;
        }

        private static void EnsureDirectory(string path)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
        }
    }
}
