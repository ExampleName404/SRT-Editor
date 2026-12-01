using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace SrtEditor;

internal sealed record WhisperModelInfo(string Id, string Name, long Size, string Sha256, string Description)
{
    private const long BytesPerMebibyte = 1024 * 1024;

    public string FileName => $"ggml-{Id}.bin";
    public string DisplaySize => $"{(Size + BytesPerMebibyte - 1) / BytesPerMebibyte} МиБ";
}

internal static class WhisperModel
{
    private static readonly WhisperModelInfo BaseModel = new("base", "Base", 147_951_465,
        "60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE", "Баланс скорости и качества");

    public static IReadOnlyList<WhisperModelInfo> Catalog { get; } = Array.AsReadOnly<WhisperModelInfo>(
    [
        new("tiny", "Tiny", 77_691_713,
            "BE07E048E1E599AD46341C8D2A135645097A538221678B7ACDD1B1919C6E1B21", "Быстрее и компактнее"),
        BaseModel,
        new("small", "Small", 487_601_967,
            "1BE3A9B2063867B937E64E2EC7483364A79917E157FA98C5D94B5C1FFFEA987B", "Обычно точнее и медленнее")
    ]);

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly SemaphoreSlim FileGate = new(1);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SrtEditor/1.0");
        return client;
    }

    public static WhisperModelInfo Selected
    {
        get
        {
            string? id = EditorPreferences.ReadWhisperModelId();
            return Catalog.FirstOrDefault(model => model.Id == id) ?? BaseModel;
        }
    }

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "cache", "models");

    public static string DirectoryPath
    {
        get
        {
            string? configured = EditorPreferences.ReadWhisperModelDirectory();
            try
            {
                return configured is not null && Path.IsPathFullyQualified(configured)
                    ? Path.GetFullPath(configured)
                    : DefaultDirectory;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return DefaultDirectory;
            }
        }
    }

    public static bool IsInstalled(WhisperModelInfo model) => IsInstalled(model, DirectoryPath);

    public static bool IsInstalled(WhisperModelInfo model, string directory) =>
        new FileInfo(Path.Combine(directory, model.FileName)) is { Exists: true } file && file.Length == model.Size;

    public static async Task<string> GetPathAsync(WhisperModelInfo model, string directory,
        IProgress<TranscriptionProgress>? progress, CancellationToken cancellationToken)
    {
        await FileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string path = Path.Combine(directory, model.FileName);
            progress?.Report(new($"Проверка Whisper {model.Name}…"));
            if (await IsValidAsync(path, model, cancellationToken).ConfigureAwait(false))
                return path;

            if (File.Exists(path))
                throw new IOException($"Файл «{model.FileName}» в выбранной папке отличается от модели Whisper. Выберите другую папку или переместите этот файл.");

            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.download");
            bool ownsTemporary = false;
            try
            {
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 128 * 1024, useAsync: true))
                {
                    ownsTemporary = true;
                    await DownloadAsync(model, output, progress, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temporary, path);
                    ownsTemporary = false;
                }
                catch (IOException)
                {
                    // Another editor process may have finished downloading the same model.
                    if (!await IsValidAsync(path, model, cancellationToken).ConfigureAwait(false))
                        throw;
                }

                return path;
            }
            finally
            {
                if (ownsTemporary)
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        finally
        {
            FileGate.Release();
        }
    }

    public static async Task<bool> RemoveAsync(WhisperModelInfo model, string directory, CancellationToken cancellationToken)
    {
        await FileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string path = Path.Combine(directory, model.FileName);
            if (!await IsValidAsync(path, model, cancellationToken).ConfigureAwait(false))
                return false;

            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(path);
            return true;
        }
        finally
        {
            FileGate.Release();
        }
    }

    private static async Task DownloadAsync(WhisperModelInfo model, Stream output,
        IProgress<TranscriptionProgress>? progress, CancellationToken cancellationToken)
    {
        string message = $"Скачивание Whisper {model.Name} ({model.DisplaySize})…";
        progress?.Report(new(message, 0));
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var readTimeout = TimeSpan.FromSeconds(60);
        connection.CancelAfter(readTimeout);
        try
        {
            var uri = new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{model.FileName}");
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, connection.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long announced && announced != model.Size)
                throw new InvalidDataException("Сервер вернул модель неожиданного размера.");

            await using var input = await response.Content.ReadAsStreamAsync(connection.Token).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long written = 0;
            int previousPercent = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, connection.Token).ConfigureAwait(false)) != 0)
            {
                written += read;
                if (written > model.Size)
                    throw new InvalidDataException("Сервер вернул модель неожиданного размера.");

                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                connection.CancelAfter(readTimeout);
                int percent = (int)(100 * written / model.Size);
                if (percent != previousPercent)
                    progress?.Report(new(message, previousPercent = percent));
            }

            if (written != model.Size || Convert.ToHexString(hash.GetHashAndReset()) != model.Sha256)
                throw new InvalidDataException("Скачанная модель повреждена. Попробуйте ещё раз.");
        }
        catch (HttpRequestException exception)
        {
            throw new IOException("Не удалось скачать модель Whisper. Проверьте подключение к интернету и повторите попытку.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Сервер модели слишком долго не отвечал. Попробуйте ещё раз.", exception);
        }
    }

    private static async Task<bool> IsValidAsync(string path, WhisperModelInfo model, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 128 * 1024, useAsync: true);
            return stream.Length == model.Size &&
                Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)) == model.Sha256;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
