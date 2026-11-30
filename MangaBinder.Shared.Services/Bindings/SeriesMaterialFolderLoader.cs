using MangaBinder.Helpers;
using MangaBinder.Settings;

namespace MangaBinder.Bindings;

/// <summary>
/// 素材フォルダの状態を解析するサービスです。
/// </summary>
public class SeriesMaterialFolderLoader
{
	private readonly MaterialArchiveExtractor archiveExtractor;

	private readonly MaterialArchiveRepository archiveRepository;

	/// <summary>
	/// <see cref="SeriesMaterialFolderLoader"/> の新しいインスタンスを初期化します。
	/// </summary>
	/// <param name="archiveExtractor">Archive 内部構造を解析するサービス。</param>
	/// <param name="archiveRepository">Archive キャッシュを管理するリポジトリ。</param>
	public SeriesMaterialFolderLoader(
		MaterialArchiveExtractor archiveExtractor,
		MaterialArchiveRepository archiveRepository)
	{
		this.archiveExtractor = archiveExtractor ?? throw new ArgumentNullException(nameof(archiveExtractor));
		this.archiveRepository = archiveRepository ?? throw new ArgumentNullException(nameof(archiveRepository));
	}

	/// <summary>
	/// 指定された作品の素材フォルダ状態を取得します。
	/// </summary>
	/// <param name="series">対象の作品。</param>
	/// <param name="cancellationToken">キャンセルトークン。</param>
	/// <returns>素材フォルダの解析結果。</returns>
	public ValueTask<MaterialFolderResult> GetMaterialsAsync(
		MangaSeries series,
		CancellationToken cancellationToken)
	{
		// 素材フォルダの利用可否を確認
		var availabilityResult = MaterialSourceAvailabilityHelper.CheckAvailability(series);

		if (!availabilityResult.IsSuccess)
		{
			// 異常系：利用可否確認結果からの変換
			return ValueTask.FromResult(new MaterialFolderResult
			{
				Status = availabilityResult.Status,
				TargetPath = availabilityResult.TargetPath ?? string.Empty,
			});
		}

		// 正常系: 素材ツリーを生成（バックグラウンドで実行）
		// availabilityResult.TargetPath は IsSuccess時には必ず値を持つ
		var materialPath = availabilityResult.TargetPath!;
		var materialSource = series.Sources.FirstOrDefault(s => s.Role == FolderRole.Material);

		return new ValueTask<MaterialFolderResult>(
			Task.Run(
				async () =>
				{
					var result = await this.BuildMaterialTreeAsync(materialPath, series.SeriesId, materialSource!.SourceId, cancellationToken);

					// HasNestedArchive を更新・保存
					if (result.Status == MaterialFolderStatus.Success)
					{
						series.HasNestedArchive = result.HasNestedArchive;
						await this.archiveRepository.UpdateMangaSeriesAsync(series, cancellationToken);
					}

					return result;
				},
				cancellationToken));
	}

	/// <summary>
	/// 素材フォルダツリーを構築します。
	/// </summary>
	private async Task<MaterialFolderResult> BuildMaterialTreeAsync(string materialPath, long seriesId, long sourceId, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		// Archiveキャッシュを事前取得
		var archiveCache = await this.archiveRepository.GetArchivesBySourceIdAsync(sourceId, cancellationToken);

		// 現物に存在するアーカイブパスを記録するセット
		var existingArchivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		// Root ノード相当の MaterialItem を生成
		var rootItem = new MaterialItemDto
		{
			ItemType = MaterialItemType.Root,
			Name = Path.GetFileName(materialPath),
			FullPath = materialPath,
			SourcePath = materialPath,
		};

		// フォルダ直下を走査して子を追加
		await this.PopulateFolderAsync(rootItem, materialPath, archiveCache, existingArchivePaths, seriesId, sourceId, cancellationToken);

		// 削除済みアーカイブのキャッシュを掃除
		await this.cleanupDeletedArchivesAsync(archiveCache, existingArchivePaths, sourceId, cancellationToken);

		// Nested Archive の集約判定：現物に存在するアーカイブのみを対象
		var hasNestedArchive = archiveCache
			.Where(kvp => existingArchivePaths.Contains(kvp.Key))
			.Any(kvp => kvp.Value.IsNestedArchive);

		// NestedArchive に該当する外側アーカイブファイル名を抽出（現物のみ対象）
		var nestedArchiveFileNames = archiveCache
			.Where(kvp => existingArchivePaths.Contains(kvp.Key))
			.Where(kvp => kvp.Value.IsNestedArchive)
			.Select(kvp => Path.GetFileName(kvp.Value.ArchivePath))
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => name)
			.ToList();

		return new MaterialFolderResult
		{
			Status = MaterialFolderStatus.Success,
			TargetPath = materialPath,
			Materials = [rootItem],
			HasNestedArchive = hasNestedArchive,
			NestedArchiveFileNames = nestedArchiveFileNames,
		};
	}

	/// <summary>
	/// フォルダを走査して子 MaterialItem を生成し、親に追加します。
	/// </summary>
	private async Task PopulateFolderAsync(
		MaterialItemDto parentItem,
		string folderPath,
		Dictionary<string, MaterialArchiveRepository.ArchiveCacheInfo> archiveCache,
		HashSet<string> existingArchivePaths,
		long seriesId,
		long sourceId,
		CancellationToken cancellationToken)
	{
		if (!Directory.Exists(folderPath))
			return;

		// サブフォルダを処理
		foreach (var dir in Directory.EnumerateDirectories(folderPath).OrderBy(d => d))
		{
			cancellationToken.ThrowIfCancellationRequested();

			var isSelectable = this.ContainsDirectImages(dir);
			var (fileCount, totalImageBytes) = this.GetDirectImageStats(dir);
			var folderItem = new MaterialItemDto
			{
				ItemType = MaterialItemType.Folder,
				Name = Path.GetFileName(dir),
				FullPath = dir,
				FileCount = fileCount,
				TotalImageBytes = totalImageBytes,
				SourcePath = dir,
				IsSelectableByDefault = isSelectable,
				SelectionDisabledReason = isSelectable ? string.Empty : "直下に画像ファイルが存在しません",
			};

			// 再帰的にサブフォルダを走査
			await this.PopulateFolderAsync(folderItem, dir, archiveCache, existingArchivePaths, seriesId, sourceId, cancellationToken);
			parentItem.Children.Add(folderItem);
		}

		// ファイルを処理
		foreach (var file in Directory.EnumerateFiles(folderPath).OrderBy(f => f))
		{
			cancellationToken.ThrowIfCancellationRequested();

			var ext = Path.GetExtension(file);
			var fileType = SupportedExtensionHelper.GetFileType(ext);

			if (fileType == FileType.Archive)
			{
				var fileInfo = new FileInfo(file);
				long bytes = fileInfo.Length;
				var sizeText = bytes >= 1024L * 1024 * 1024
					? $"{bytes / (1024.0 * 1024 * 1024):F1} GB"
					: $"{bytes / (1024.0 * 1024):F1} MB";

				var archiveItem = new MaterialItemDto
				{
					ItemType = MaterialItemType.Archive,
					Name = Path.GetFileName(file),
					FullPath = file,
					FileSizeText = sizeText,
					FileSizeBytes = bytes,
					SourcePath = file,
				};

				// Archive 内部構造を解析して子を追加
				await this.PopulateArchiveAsync(archiveItem, file, archiveCache, existingArchivePaths, seriesId, sourceId, cancellationToken);
				parentItem.Children.Add(archiveItem);
			}
			else if (fileType == FileType.Epub)
			{
				var epubItem = new MaterialItemDto
				{
					ItemType = MaterialItemType.Epub,
					Name = Path.GetFileName(file),
					FullPath = file,
					SourcePath = file,
					IsSelectableByDefault = true,
				};
				parentItem.Children.Add(epubItem);
			}
		}
	}

	/// <summary>
	/// Archive ファイル内部のフォルダ構造を解析して、親 MaterialItem に子を追加します。
	/// キャッシュが一致する場合はDBから復元し、不一致の場合は解析→保存します。
	/// 再スキャン結果はメモリ上の archiveCache にも反映されます。
	/// </summary>
	private async Task PopulateArchiveAsync(
		MaterialItemDto archiveItem,
		string archivePath,
		Dictionary<string, MaterialArchiveRepository.ArchiveCacheInfo> archiveCache,
		HashSet<string> existingArchivePaths,
		long seriesId,
		long sourceId,
		CancellationToken cancellationToken)
	{
		try
		{
			// 処理対象アーカイブとして記録
			existingArchivePaths.Add(archivePath);

			// キャッシュ一致確認
			if (archiveCache.TryGetValue(archivePath, out var cacheInfo))
			{
				var fileInfo = new FileInfo(archivePath);
				if (fileInfo.Length == cacheInfo.FileSize &&
					fileInfo.LastWriteTime == cacheInfo.LastWriteTime)
				{
					// キャッシュサイズ・更新日時が一致している場合
					// DBから復元
					await this.restoreArchiveFromCacheAsync(archiveItem, cacheInfo, archivePath, cancellationToken);
					return;
				}
			}

			// キャッシュなし・不一致 → Archive を解析
			var archiveFile = await this.archiveExtractor.ExtractAsync(archivePath, cancellationToken);

			// フォルダと NestedArchive をキャッシュエントリへ変換して結合（キャッシュ復元と同じ復元処理を使うため）
			var entryCache = this.ConvertFoldersToEntryCacheInfos(archiveFile.Folders);
			entryCache.AddRange(this.ConvertNestedArchivesToEntryCacheInfos(archiveFile.NestedArchives));

			var scannedCacheInfo = new MaterialArchiveRepository.ArchiveCacheInfo
			{
				MaterialArchiveId = cacheInfo?.MaterialArchiveId ?? 0,
				ArchivePath = archiveFile.ArchivePath,
				FileSize = archiveFile.FileSize,
				LastWriteTime = archiveFile.LastWriteTime,
				IsNestedArchive = archiveFile.IsNestedArchive,
				HasArchiveFile = entryCache.Any(e => e.HasArchiveFile),
				Entries = entryCache,
			};

			// メモリ上のキャッシュ情報から MaterialItem ツリーを復元
			await this.restoreArchiveFromCacheAsync(archiveItem, scannedCacheInfo, archivePath, cancellationToken);

			// DBに保存
			await this.archiveRepository.SaveArchiveAsync(seriesId, sourceId, archiveFile, cancellationToken);

			// メモリ上の archiveCache を更新（再スキャン結果を即時反映）
			archiveCache[archivePath] = scannedCacheInfo;
		}
		catch
		{
			// Archive 解析エラーは無視（既存の MaterialFolderSeriesExtractor と同様）
		}
	}

	/// <summary>
	/// DBキャッシュから Archive の MaterialItem ツリーを復元します。
	/// </summary>
	private async ValueTask restoreArchiveFromCacheAsync(
		MaterialItemDto archiveItem,
		MaterialArchiveRepository.ArchiveCacheInfo cacheInfo,
		string archivePath,
		CancellationToken cancellationToken)
	{
		// フォルダエントリと NestedArchive エントリの両方を復元対象とする
		var allEntries = cacheInfo.Entries;

		// ParentEntryPath が null/空文字のエントリを外側アーカイブ直下として扱う
		var rootEntries = allEntries
			.Where(e => string.IsNullOrEmpty(e.ParentEntryPath))
			.OrderBy(e => e.EntryPath, StringComparer.OrdinalIgnoreCase)
			.ToList();

		foreach (var entry in rootEntries)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var materialItem = this.restoreArchiveEntryToMaterialItem(entry, allEntries, archivePath);
			archiveItem.Children.Add(materialItem);
		}

		await ValueTask.CompletedTask;
	}

	/// <summary>
	/// ArchiveEntry キャッシュから MaterialItem を復元します（再帰的）。
	/// </summary>
	private MaterialItemDto restoreArchiveEntryToMaterialItem(
		MaterialArchiveRepository.ArchiveEntryCacheInfo entry,
		List<MaterialArchiveRepository.ArchiveEntryCacheInfo> allEntries,
		string archivePath)
	{
		var displayName = GetArchiveEntryName(entry.EntryPath);

		// NestedArchive はファイルなので、子を持たず選択不可のノードとして返す
		if (entry.EntryType == ArchiveEntryType.NestedArchive)
		{
			return new MaterialItemDto
			{
				ItemType = MaterialItemType.NestedArchive,
				Name = displayName,
				FullPath = $"{archivePath}/{entry.EntryPath}",
				FileCount = 0,
				TotalImageBytes = 0,
				SourcePath = archivePath,
				ArchiveEntryPrefix = entry.EntryPath,
				IsSelectableByDefault = false,
			};
		}

		var item = new MaterialItemDto
		{
			ItemType = MaterialItemType.Folder,
			Name = displayName,
			FullPath = $"{archivePath}/{entry.EntryPath}",
			FileCount = entry.FileCount,
			TotalImageBytes = entry.TotalImageBytes,
			SourcePath = archivePath,
			ArchiveEntryPrefix = entry.EntryPath,
			IsSelectableByDefault = entry.IsSelectable,
			SelectionDisabledReason = entry.SelectionDisabledReason,
		};

		// 子エントリ（フォルダ・NestedArchive）を同一階層で EntryPath 順に再帰的に復元
		var childEntries = allEntries
			.Where(e => string.Equals(e.ParentEntryPath, entry.EntryPath, StringComparison.OrdinalIgnoreCase))
			.OrderBy(e => e.EntryPath, StringComparer.OrdinalIgnoreCase)
			.ToList();
		foreach (var childEntry in childEntries)
		{
			var childItem = this.restoreArchiveEntryToMaterialItem(childEntry, allEntries, archivePath);
			item.Children.Add(childItem);
		}

		return item;
	}

	/// <summary>
	/// アーカイブ内部パスから表示名を抽出します。
	/// </summary>
	/// <param name="entryPath">アーカイブ内部パス（/ 区切り）。</param>
	/// <returns>表示名。</returns>
	private static string GetArchiveEntryName(string entryPath)
	{
		var normalized = entryPath.TrimEnd('/');
		var index = normalized.LastIndexOf('/');
		return index < 0 ? normalized : normalized[(index + 1)..];
	}

	/// <summary>
	/// 指定フォルダが直下に画像ファイルを含むかどうかを判定します。
	/// </summary>
	private bool ContainsDirectImages(string folderPath)
	{
		try
		{
			return Directory.EnumerateFiles(folderPath)
				.Any(f => SupportedExtensionHelper.GetFileType(Path.GetExtension(f)) == FileType.Image);
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// 指定フォルダの直下にある画像ファイル数をカウントします。
	/// </summary>
	private int CountDirectImages(string folderPath)
	{
		try
		{
			return Directory.EnumerateFiles(folderPath)
				.Count(f => SupportedExtensionHelper.GetFileType(Path.GetExtension(f)) == FileType.Image);
		}
		catch
		{
			return 0;
		}
	}

	/// <summary>
	/// 指定フォルダの直下にある画像ファイルの統計情報を取得します。
	/// FileCount と TotalImageBytes を1回の走査で取得します。
	/// </summary>
	private (int FileCount, long TotalImageBytes) GetDirectImageStats(string folderPath)
	{
		try
		{
			int fileCount = 0;
			long totalBytes = 0L;

			foreach (var file in Directory.EnumerateFiles(folderPath))
			{
				if (SupportedExtensionHelper.GetFileType(Path.GetExtension(file)) == FileType.Image)
				{
					fileCount++;
					var fileInfo = new FileInfo(file);
					totalBytes += fileInfo.Length;
				}
			}

			return (fileCount, totalBytes);
		}
		catch
		{
			return (0, 0L);
		}
	}

	/// <summary>
	/// ArchiveFolderItem リストから ArchiveEntryCacheInfo リストへ変換します（再帰的）。
	/// </summary>
	private List<MaterialArchiveRepository.ArchiveEntryCacheInfo> ConvertFoldersToEntryCacheInfos(
		List<ArchiveFolderItem> folders)
	{
		var result = new List<MaterialArchiveRepository.ArchiveEntryCacheInfo>();

		foreach (var folder in folders)
		{
			// フォルダエントリをキャッシュエントリに変換
			var entryCache = new MaterialArchiveRepository.ArchiveEntryCacheInfo
			{
				EntryPath = folder.EntryPath,
				ParentEntryPath = string.IsNullOrEmpty(folder.ParentEntryPath) ? null : folder.ParentEntryPath,
				FileCount = folder.FileCount,
				IsSelectable = folder.IsSelectable,
				SelectionDisabledReason = string.IsNullOrEmpty(folder.SelectionDisabledReason) ? string.Empty : folder.SelectionDisabledReason,
				HasArchiveFile = folder.HasArchiveFile,
				TotalImageBytes = folder.TotalImageBytes,
				EntryType = ArchiveEntryType.Folder,
			};
			result.Add(entryCache);

			// 子フォルダを再帰的に変換
			var childEntries = this.ConvertFoldersToEntryCacheInfos(folder.Children);
			result.AddRange(childEntries);
		}

		return result;
	}

	/// <summary>
	/// NestedArchiveItem リストから ArchiveEntryCacheInfo リストへ変換します。
	/// 保存処理と同様に、空文字の親エントリパスは null として扱います。
	/// </summary>
	private List<MaterialArchiveRepository.ArchiveEntryCacheInfo> ConvertNestedArchivesToEntryCacheInfos(
		List<NestedArchiveItem> nestedArchives)
	{
		return nestedArchives
			.Select(nestedArchive => new MaterialArchiveRepository.ArchiveEntryCacheInfo
			{
				EntryType = ArchiveEntryType.NestedArchive,
				EntryPath = nestedArchive.EntryPath,
				ParentEntryPath = string.IsNullOrEmpty(nestedArchive.ParentEntryPath) ? null : nestedArchive.ParentEntryPath,
				FileCount = 0,
				TotalImageBytes = 0,
				IsSelectable = false,
				HasArchiveFile = false,
			})
			.ToList();
	}

	/// <summary>
	/// 削除済みアーカイブのキャッシュを掃除します。
	/// 素材フォルダ内に現存しないアーカイブで、DBに残っているキャッシュを削除します。
	/// </summary>
	private async Task cleanupDeletedArchivesAsync(
		Dictionary<string, MaterialArchiveRepository.ArchiveCacheInfo> archiveCache,
		HashSet<string> existingArchivePaths,
		long sourceId,
		CancellationToken cancellationToken)
	{
		// archiveCache に存在するが existingArchivePaths に存在しないアーカイブを抽出
		var deletedArchivePaths = archiveCache.Keys
			.Where(cachePath => !existingArchivePaths.Contains(cachePath))
			.ToList();

		// 各削除済みアーカイブについて、DBキャッシュを削除
		foreach (var deletedPath in deletedArchivePaths)
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				// DBから削除
				await this.archiveRepository.DeleteArchiveAsync(sourceId, deletedPath, cancellationToken);

				// メモリ上の archiveCache からも削除
				archiveCache.Remove(deletedPath);
			}
			catch
			{
				// 削除エラーは無視（ロギングなし）
			}
		}
	}
}