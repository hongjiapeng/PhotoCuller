namespace PhotoCuller.Infrastructure.Export;

public sealed record ExportResult(int Copied, int Renamed, IReadOnlyList<string> Errors);

public static class OriginalPhotoExporter
{
    public static ExportResult Copy(IEnumerable<string> paths, string folder, IProgress<int>? progress = null)
    {
        var errors = new List<string>();
        int copied = 0, renamed = 0;
        foreach (var source in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var name = Path.GetFileName(source);
                var target = Path.Combine(folder, name);
                if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{name} 已在目标文件夹中");
                    continue;
                }

                for (int suffix = 1; ; suffix++)
                {
                    try
                    {
                        File.Copy(source, target, overwrite: false);
                        copied++;
                        if (suffix > 1) renamed++;
                        break;
                    }
                    catch (IOException ex) when ((ex.HResult & 0xffff) is 80 or 183)
                    {
                        // Windows ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS.
                        target = Path.Combine(folder,
                            $"{Path.GetFileNameWithoutExtension(name)} ({suffix + 1}){Path.GetExtension(name)}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{source}：{ex.Message}");
            }
            finally
            {
                progress?.Report(copied + errors.Count);
            }
        }

        return new(copied, renamed, errors);
    }
}
