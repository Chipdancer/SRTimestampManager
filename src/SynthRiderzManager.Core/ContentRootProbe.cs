using System;
using System.IO;
using System.Threading;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    public static class ContentRootProbe
    {
        public static ContentRootState Probe(
            string rootPath,
            ILogHandler logger,
            CancellationToken cancellationToken = default)
        {
            string fullPath = Path.GetFullPath(rootPath);
            var state = new ContentRootState
            {
                RootPath = fullPath,
                Layout = DetectLayout(fullPath),
            };

            if (!Directory.Exists(fullPath))
            {
                state.TimestampProbeResult = "content root does not exist";
                return state;
            }

            ProbeTimestampCapability(fullPath, state, logger, cancellationToken);
            ProbeAtomicRename(fullPath, state, logger, cancellationToken);
            return state;
        }

        private static string DetectLayout(string rootPath)
        {
            ContentTypeDescriptor avatars = ContentTypeCatalog.Get(ContentType.Avatar);
            bool hasModernAvatars = Directory.Exists(
                Path.Combine(rootPath, avatars.LibraryDirectory));
            bool hasClassicAvatars = !string.IsNullOrWhiteSpace(avatars.AlternateLibraryDirectory) &&
                Directory.Exists(Path.Combine(rootPath, avatars.AlternateLibraryDirectory));
            return hasClassicAvatars && !hasModernAvatars ? "classic" : "modern";
        }

        private static void ProbeTimestampCapability(
            string rootPath,
            ContentRootState state,
            ILogHandler logger,
            CancellationToken cancellationToken)
        {
            string probePath = Path.Combine(
                rootPath,
                ".srm-timestamp-probe-" + Guid.NewGuid().ToString("N"));
            DateTime expected = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.WriteAllText(probePath, "probe");
                File.SetLastWriteTimeUtc(probePath, expected);
                DateTime actual = File.GetLastWriteTimeUtc(probePath);
                state.TimestampCapability = Math.Abs((actual - expected).TotalSeconds) <= 2
                    ? TimestampCapabilities.Supported
                    : TimestampCapabilities.Unsupported;
                state.TimestampProbeResult =
                    $"expected {expected:O}; read {actual:O}";
            }
            catch (Exception e)
            {
                state.TimestampCapability = TimestampCapabilities.Unsupported;
                state.TimestampProbeResult = e.Message;
                logger.DebugLog($"Timestamp capability probe failed for {rootPath}: {e.Message}");
            }
            finally
            {
                state.TimestampProbeAtUtc = DateTime.UtcNow;
                TryDelete(probePath, logger);
            }
        }

        private static void ProbeAtomicRename(
            string rootPath,
            ContentRootState state,
            ILogHandler logger,
            CancellationToken cancellationToken)
        {
            string sourcePath = Path.Combine(
                rootPath,
                ".srm-rename-probe-" + Guid.NewGuid().ToString("N"));
            string targetPath = sourcePath + ".moved";
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.WriteAllText(sourcePath, "probe");
                File.Move(sourcePath, targetPath);
                state.AtomicRenameSupported = File.Exists(targetPath);
            }
            catch (Exception e)
            {
                state.AtomicRenameSupported = false;
                logger.DebugLog($"Atomic rename probe failed for {rootPath}: {e.Message}");
            }
            finally
            {
                state.AtomicRenameProbeAtUtc = DateTime.UtcNow;
                TryDelete(sourcePath, logger);
                TryDelete(targetPath, logger);
            }
        }

        private static void TryDelete(string path, ILogHandler logger)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception e)
            {
                logger.DebugLog($"Failed to delete probe file {path}: {e.Message}");
            }
        }
    }
}
