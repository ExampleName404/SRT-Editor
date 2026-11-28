using System.IO;
using System.Security.Cryptography;

namespace SrtEditor.Tests;

internal static class WhisperModelTests
{
    public static void Run() => CachedModelLifecycle().GetAwaiter().GetResult();

    private static async Task CachedModelLifecycle()
    {
        string directory = Directory.CreateTempSubdirectory("SrtEditor-model-test-").FullName;
        byte[] payload = [1, 2, 3, 4];
        var model = new WhisperModelInfo("test", "Test", payload.Length, Convert.ToHexString(SHA256.HashData(payload)), "");
        string path = Path.Combine(directory, model.FileName);
        string unrelated = Path.Combine(directory, "unrelated.bin");
        try
        {
            await File.WriteAllBytesAsync(path, payload).ConfigureAwait(false);
            await File.WriteAllTextAsync(unrelated, "Retain this file").ConfigureAwait(false);
            Check.True(WhisperModel.IsInstalled(model, directory), "The configured directory contains the cached model.");
            string cached = await WhisperModel.GetPathAsync(model, directory, null, CancellationToken.None).ConfigureAwait(false);
            Check.True(cached == path, "An existing valid model is reused immediately.");

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                await WhisperModel.RemoveAsync(model, directory, cancellation.Token).ConfigureAwait(false);
                throw new InvalidOperationException("Cancelled removal completed successfully.");
            }
            catch (OperationCanceledException)
            {
                Check.True(File.Exists(path), "Cancelling removal preserves the installed model.");
            }

            byte[] foreignContent = [4, 3, 2, 1];
            await File.WriteAllBytesAsync(path, foreignContent).ConfigureAwait(false);
            Check.True(!await WhisperModel.RemoveAsync(model, directory, CancellationToken.None).ConfigureAwait(false),
                "A file with the correct name and size but a different checksum cannot be removed.");
            try
            {
                await WhisperModel.GetPathAsync(model, directory, null, CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException("An unrelated file was accepted as the model.");
            }
            catch (IOException)
            {
                Check.True(File.ReadAllBytes(path).SequenceEqual(foreignContent),
                    "Installation leaves a conflicting unrelated file untouched.");
            }

            await File.WriteAllBytesAsync(path, payload).ConfigureAwait(false);
            Check.True(await WhisperModel.RemoveAsync(model, directory, CancellationToken.None).ConfigureAwait(false),
                "Verified model can be removed.");
            Check.True(!File.Exists(path) && File.Exists(unrelated), "Removing a model keeps other files in the directory.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(unrelated);
            Directory.Delete(directory);
        }
    }
}
