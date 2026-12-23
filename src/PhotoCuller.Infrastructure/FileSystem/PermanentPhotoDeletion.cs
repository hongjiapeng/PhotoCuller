using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PhotoCuller.Core.Enums;
using PhotoCuller.Core.Models;
using PhotoCuller.Infrastructure.Database;

namespace PhotoCuller.Infrastructure.FileSystem;

public sealed class PermanentPhotoDeletion(DbContextOptions<PhotoCullerDbContext> options)
{
    public async Task<string> GetTargetAsync(Guid id)
    {
        await using var db = new PhotoCullerDbContext(options);
        return (await ResolveAsync(db, id)).Path;
    }

    private static async Task<(PhotoItem Photo, string Path, Guid? MoveId)> ResolveAsync(
        PhotoCullerDbContext db, Guid id)
    {
        var photo = await db.Photos.SingleOrDefaultAsync(p => p.Id == id);
        if (photo is null || photo.RecommendationStatus is not
            (RecommendationStatus.ManualDelete or RecommendationStatus.ToDelete))
            throw new InvalidOperationException("照片已不在待删除列表中。");

        if (!photo.IsMovedToTrash) return (photo, photo.FilePath, null);

        // A move can rename a collision. Never fall back to the original path.
        var move = await db.FileOperationLogs
            .Where(l => l.SourcePath == photo.FilePath && l.OperationType == OperationType.MoveToTrash
                && l.Status == OperationStatus.Success && l.IsUndoable)
            .OrderByDescending(l => l.OperationTime).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("找不到对应的移动记录，无法确认照片位置。");
        return (photo, move.TargetPath, move.Id);
    }

    // The caller freezes the visible selection before asking for confirmation.
    // Commit per file so one missing or locked photo cannot roll back earlier removals.
    public async Task<IReadOnlyList<string>> DeleteManyAsync(
        IReadOnlyList<(Guid Id, string SourcePath, bool Moved)> confirmed,
        IProgress<int>? progress = null)
    {
        var errors = new List<string>();
        int completed = 0;
        foreach (var item in confirmed)
        {
            try
            {
                var path = item.Moved ? await GetTargetAsync(item.Id) : item.SourcePath;
                await DeleteCoreAsync(item.Id, path, item.SourcePath, item.Moved);
            }
            catch (Exception ex)
            {
                errors.Add($"{item.SourcePath} — {ex.Message}");
            }
            progress?.Report(++completed);
        }
        return errors;
    }

    public Task DeleteAsync(Guid id, string confirmedPath)
        => DeleteCoreAsync(id, confirmedPath, null, null);

    private async Task DeleteCoreAsync(Guid id, string confirmedPath, string? sourcePath, bool? moved)
    {
        await using var db = new PhotoCullerDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var (photo, path, moveId) = await ResolveAsync(db, id);
        if (path != confirmedPath || !Path.IsPathFullyQualified(path)
            || (sourcePath != null && (photo.FilePath != sourcePath || photo.IsMovedToTrash != moved)))
            throw new InvalidOperationException("照片路径已变化，请重新确认。");

        var file = new FileInfo(path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || file.Length != photo.FileSize || file.LastWriteTimeUtc != photo.ModifiedTime)
            throw new IOException("文件不存在或已变化，请重新扫描。");

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 65536, useAsync: true);
        if (!string.IsNullOrEmpty(photo.Sha256Hash))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            if (!hash.Equals(photo.Sha256Hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("文件内容已变化，请重新扫描。");
        }

        await db.Photos.Where(p => p.Id == id).ExecuteDeleteAsync();
        if (moveId.HasValue)
            await db.FileOperationLogs.Where(l => l.Id == moveId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.IsUndoable, false));

        if (photo.GroupId is Guid groupId)
        {
            var members = db.Photos.Where(p => p.GroupId == groupId);
            var group = db.PhotoGroups.Where(g => g.Id == groupId);
            var count = await members.CountAsync();
            if (count < 2)
            {
                await members.ExecuteUpdateAsync(s => s.SetProperty(p => p.GroupId, (Guid?)null));
                await group.ExecuteDeleteAsync();
            }
            else
            {
                var next = await members.Where(p => !p.IsMovedToTrash
                        && p.RecommendationStatus != RecommendationStatus.ManualDelete
                        && p.RecommendationStatus != RecommendationStatus.ToDelete)
                    .OrderByDescending(p => p.OverallScore).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
                await group.ExecuteUpdateAsync(s => s.SetProperty(g => g.PhotoCount, count)
                    .SetProperty(g => g.RecommendedPhotoId,
                        g => g.RecommendedPhotoId == id ? next : g.RecommendedPhotoId));
            }
        }

        File.Delete(path);
        try { await transaction.CommitAsync(); }
        catch (Exception ex)
        {
            throw new IOException("文件已删除，但照片库更新失败，请重新扫描。", ex);
        }
    }
}
