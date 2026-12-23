using PhotoCuller.Infrastructure.Export;
using Xunit;

namespace PhotoCuller.Tests.InfrastructureTests;

public sealed class OriginalPhotoExporterTests
{
    [Fact]
    public void Copy_PreservesOriginalsAndExistingFiles_AndContinuesAfterMissingFile()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(root.FullName, "照片.JPG");
            var second = Path.Combine(root.CreateSubdirectory("b").FullName, "照片.JPG");
            var folder = root.CreateSubdirectory("output").FullName;
            var existing = Path.Combine(folder, "照片.JPG");
            File.WriteAllBytes(first, [1, 2, 3]);
            File.WriteAllBytes(second, [4, 5]);
            File.WriteAllBytes(existing, [6]);
            var result = OriginalPhotoExporter.Copy(
                [first, first, Path.Combine(root.FullName, "missing.jpg"), second, existing], folder);

            Assert.Equal(2, result.Copied);
            Assert.Equal(2, result.Renamed);
            Assert.Equal(2, result.Errors.Count);
            Assert.Equal(new byte[] { 6 }, File.ReadAllBytes(existing));
            Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(Path.Combine(folder, "照片 (2).JPG")));
            Assert.Equal(File.ReadAllBytes(second), File.ReadAllBytes(Path.Combine(folder, "照片 (3).JPG")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
