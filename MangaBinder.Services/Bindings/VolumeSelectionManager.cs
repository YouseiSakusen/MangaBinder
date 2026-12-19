using System.Text.Json;
using HalationGhost.Utilities;
using MangaBinder.Bindings;
using MangaBinder.Helpers;
using MangaBinder.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MangaBinder.Bindings;

/// <summary>
/// 巻選択工程における素材の初期化を担当する Manager です。
/// SeriesMaterialFolderLoader の解析結果を BindingStore.Materials へ反映します。
/// </summary>
public class VolumeSelectionManager
{
	private readonly BindingStore bindingStore;
	private readonly MangaSeriesStore mangaSeriesStore;
	private readonly SeriesMaterialFolderLoader materialFolderLoader;
	private readonly AppSettings appSettings;
	private readonly IServiceScopeFactory serviceScopeFactory;
	private readonly MaterialArchiveRepository archiveRepository;
	private readonly ILogger<VolumeSelectionManager> logger;

	/// <summary>
	/// <see cref="VolumeSelectionManager"/> の新しいインスタンスを初期化します。
	/// </summary>
	/// <param name="bindingStore">製本工程の正本状態ストア。</param>
	/// <param name="mangaSeriesStore">作品の正本状態ストア。素材再解析で作品情報が変化した場合の変更通知に使用します。</param>
	/// <param name="materialFolderLoader">素材フォルダ解析サービス。</param>
	/// <param name="appSettings">アプリケーション設定。</param>
	/// <param name="serviceScopeFactory">選択解除時に BindingManager を取得するためのスコープファクトリー。</param>
	public VolumeSelectionManager(
		BindingStore bindingStore,
		MangaSeriesStore mangaSeriesStore,
		SeriesMaterialFolderLoader materialFolderLoader,
		AppSettings appSettings,
		IServiceScopeFactory serviceScopeFactory,
		MaterialArchiveRepository archiveRepository,
		ILogger<VolumeSelectionManager> logger)
	{
		this.archiveRepository = archiveRepository ?? throw new ArgumentNullException(nameof(archiveRepository));
		this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
		this.serviceScopeFactory = serviceScopeFactory ?? throw new ArgumentNullException(nameof(serviceScopeFactory));
		this.bindingStore = bindingStore ?? throw new ArgumentNullException(nameof(bindingStore));
		this.mangaSeriesStore = mangaSeriesStore ?? throw new ArgumentNullException(nameof(mangaSeriesStore));
		this.materialFolderLoader = materialFolderLoader ?? throw new ArgumentNullException(nameof(materialFolderLoader));
		this.appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
	}

	/// <summary>
	/// 製本対象の素材を初期化します。
	/// BindingStore.BindingTarget から対象作品を取得し、
	/// SeriesMaterialFolderLoader で解析した結果を
	/// MaterialItemDto ツリーから MaterialItem ツリーへ変換して
	/// BindingStore.Materials へ格納します。
	/// </summary>
	/// <param name="cancellationToken">キャンセルトークン。</param>
	/// <returns>初期化処理の結果。</returns>
	/// <exception cref="InvalidOperationException">BindingTarget が設定されていない場合。</exception>
	public async ValueTask<VolumeSelectionInitializeResult> InitializeAsync(
		CancellationToken cancellationToken = default)
	{
		// ① BindingStore.BindingTarget から対象作品を取得
		var bindingTarget = this.bindingStore.BindingTarget.Value;
		if (bindingTarget is null)
		{
			throw new InvalidOperationException(
				"巻選択の初期化には BindingStore.BindingTarget が設定されている必要があります。");
		}

		// ② 初期化済みの場合は素材ツリーと ExpandedVolumes を再走査せず、既存の状態を維持する
		if (this.bindingStore.VolumeSelectionInitialized.Value)
		{
			// 既存の素材は保持したまま、成功結果を返す
			// BindingTarget は既に保持しており、Materials/BindingVolumes も前回状態で保持
			return new VolumeSelectionInitializeResult
			{
				Status = MaterialFolderStatus.Success,
				TargetPath = string.Empty,
				HasNestedArchive = this.bindingStore.HasNestedArchive.Value,
				NestedArchiveFileNames = [],
			};
		}

		// ③ 未初期化の場合のみ、保存済み設定の復元より前に展開先の巻フォルダ一覧を同期する
		await this.SyncExpandedVolumesAsync(cancellationToken);

		// 未初期化の場合のみ、巻フォルダ桁数を初期化する
		this.initializeVolumeFolderDigits(bindingTarget.Series);

		// ④ SeriesMaterialFolderLoader.GetMaterialsAsync() を呼び出す
		// Loader は同一インスタンスの HasNestedArchive を更新するため、呼び出し前の値を保持する
		var hadNestedArchive = bindingTarget.Series.HasNestedArchive;

		var loaderResult = await this.materialFolderLoader.GetMaterialsAsync(
			bindingTarget.Series,
			cancellationToken);

		// ⑤ Loader 失敗時
		if (loaderResult.Status != MaterialFolderStatus.Success)
		{
			// Materials・BindingVolumes は空のままで返す
			return new VolumeSelectionInitializeResult
			{
				Status = loaderResult.Status,
				TargetPath = loaderResult.TargetPath,
				HasNestedArchive = loaderResult.HasNestedArchive,
				NestedArchiveFileNames = loaderResult.NestedArchiveFileNames,
			};
		}

		// DB 更新済みの HasNestedArchive が変化した場合のみ、共有 MangaSeriesNotifier へ1回通知する
		if (hadNestedArchive != bindingTarget.Series.HasNestedArchive)
		{
			this.mangaSeriesStore.NotifySeriesChanged(bindingTarget.Series.SeriesId);
		}

		// ⑥ Success時は MaterialItemDto → MaterialItem へ再帰変換
		try
		{
			// 変換前に新しい MaterialItem ツリーを作成（完全変換まで Store には入れない）
			var convertedRoots = new List<MaterialItem>();

			foreach (var dtoRoot in loaderResult.Materials)
			{
				var materialItemRoot = this.ConvertMaterialItemDtoToMaterialItem(dtoRoot);
				convertedRoots.Add(materialItemRoot);
			}

			// 変換が完全に成功したので、Store へ反映
			foreach (var materialItem in convertedRoots)
			{
				this.bindingStore.Materials.Add(materialItem);
			}

			// 保存済みの製本設定がある場合のみ、DB から取得して復元する
			string? mismatchedVersion = null;
			if (bindingTarget.Series.HasBindingSettings)
			{
				mismatchedVersion = await this.restoreBindingSettingsAsync(bindingTarget.Series, cancellationToken);
			}

			// ⑦ 巻選択の初期化が正常完了したことを記録
			this.bindingStore.HasNestedArchive.Value = loaderResult.HasNestedArchive;
			this.bindingStore.VolumeSelectionInitialized.Value = true;

			return new VolumeSelectionInitializeResult
			{
				Status = MaterialFolderStatus.Success,
				TargetPath = loaderResult.TargetPath,
				HasNestedArchive = loaderResult.HasNestedArchive,
				NestedArchiveFileNames = loaderResult.NestedArchiveFileNames,
				MismatchedBindingSettingsVersion = mismatchedVersion,
			};
		}
		catch
		{
			// 変換途中で例外が発生した場合は、
			// 生成済みの MaterialItem を破棄して例外を再送出
			// VolumeSelectionInitialized は false のまま（再試行可能）
			foreach (var material in this.bindingStore.Materials)
			{
				material.Dispose();
			}
			this.bindingStore.Materials.Clear();

			throw;
		}
	}

	/// <summary>
	/// 指定した MaterialItem の選択状態をトグルします。
	/// 現在 IsChecked が false の場合は SelectMaterial を呼び出し、
	/// true の場合は UnselectMaterial を呼び出します。
	/// </summary>
	/// <param name="material">トグル対象の MaterialItem。</param>
	/// <param name="allowSelectionOverride">
	/// SelectMaterial 呼び出し時に使用する allowSelectionOverride フラグ。
	/// </param>
	/// <exception cref="ArgumentNullException">material が null の場合。</exception>
	public ValueTask ToggleMaterialSelectionAsync(MaterialItem material, bool allowSelectionOverride = false)
	{
		if (material is null)
		{
			throw new ArgumentNullException(nameof(material));
		}

		if (material.IsChecked.Value)
		{
			this.UnselectMaterial(material);
		}
		else
		{
			this.SelectMaterial(material, allowSelectionOverride);
		}

		return ValueTask.CompletedTask;
	}

	/// <summary>
	/// 指定した MaterialItem に対応する BindingVolume を BindingStore.BindingVolumes から削除し、
	/// Material.IsChecked を false に設定します。
	/// BindingVolume が存在しない場合でも IsChecked は false に設定します。
	/// 素材由来・展開先由来を問わず論理的な除外のみを行い、物理フォルダは削除しません。
	/// </summary>
	/// <param name="material">選択解除対象の MaterialItem。</param>
	/// <exception cref="ArgumentNullException">material が null の場合。</exception>
	public void UnselectMaterial(MaterialItem material)
	{
		if (material is null)
		{
			throw new ArgumentNullException(nameof(material));
		}

		var volume = this.FindBindingVolumeByMaterial(material);
		if (volume is not null)
		{
			this.removeBindingVolumeLogically(volume);
			this.invalidateCompletedState();
			return;
		}

		material.IsChecked.Value = false;
	}

	/// <summary>
	/// 素材削除に伴い、指定した MaterialItem の BindingVolume を除外します。
	/// 展開先由来の巻は論理除外のみ、素材由来の展開済み巻は Work 巻フォルダも削除します。
	/// </summary>
	/// <param name="material">除外対象の MaterialItem。</param>
	private async ValueTask unselectMaterialForDeletionAsync(MaterialItem material)
	{
		if (material.Type == MaterialSourceType.ExpandedFolder)
		{
			this.UnselectMaterial(material);
			return;
		}

		using var scope = this.serviceScopeFactory.CreateScope();
		var bindingManager = scope.ServiceProvider.GetRequiredService<BindingManager>();
		await bindingManager.UnselectMaterialAsync(material, true);
	}

	/// <summary>
	/// 保存済みの製本設定を DB から取得し、BindingStore へ復元します。
	/// JSON のデシリアライズはバックグラウンド、BindingStore への反映は呼び出し元コンテキストで行います。
	/// 取得・解析に失敗した場合はログを記録し、例外を再送出します。
	/// DB に設定レコードが存在しない場合は、保存済み設定なしとして扱います。
	/// </summary>
	/// <param name="series">対象作品。</param>
	/// <param name="cancellationToken">キャンセルトークン。</param>
	/// <returns>バージョン不一致で復元をスキップした場合は保存されていたバージョン。それ以外は null。</returns>
	private async ValueTask<string?> restoreBindingSettingsAsync(MangaSeries series, CancellationToken cancellationToken)
	{
		BindingSettingsDto? settings;
		try
		{
			string? settingsJson;
			using (var scope = this.serviceScopeFactory.CreateScope())
			{
				var repository = scope.ServiceProvider.GetRequiredService<BindingRepository>();
				settingsJson = await repository.GetBindingSettingsJsonAsync(series.SeriesId, cancellationToken);
			}

			if (string.IsNullOrEmpty(settingsJson))
			{
				return null;
			}

			settings = await Task.Run(
				() => JsonSerializer.Deserialize<BindingSettingsDto>(settingsJson),				cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this.logger.LogError(ex, "製本設定の取得または解析に失敗しました。SeriesId={SeriesId}", series.SeriesId);
			throw;
		}

		if (settings is null)
		{
			return null;
		}

		if (settings.Version != Constants.CurrentBindingSettingsVersion)
		{
			return settings.Version;
		}

		var materialMap = new Dictionary<(MaterialItemType, string, string, string), MaterialItem>();
		foreach (var root in this.bindingStore.Materials)
		{
			this.collectMaterials(root, materialMap);
		}

		var restoredVolumes = new List<BindingVolume>();
		var restoredExpandedPairs = new List<(ExpandedVolume ExpandedVolume, MaterialItem Material)>();
		var restoredSourceMaterials = new List<MaterialItem>();
		try
		{
			foreach (var volumeDto in settings.Volumes)
			{
				MaterialItem? material;
				if (volumeDto.Type == MaterialSourceType.ExpandedFolder)
				{
					// 展開済み由来：保存された FullPath を基準に ExpandedVolumes から検索し、実フォルダが存在する場合のみ復元する
					var expandedVolume = this.bindingStore.FindExpandedVolumeByPath(volumeDto.Material.FullPath);
					if (expandedVolume is null)
					{
						this.logWarningForUnrestoredMaterial(volumeDto);
						continue;
					}

					// Source が見つからない場合も、実フォルダがある展開済み巻は復元する（Source は null のまま）
					if (volumeDto.SourceMaterial is not null
						&& materialMap.TryGetValue(createMaterialKey(volumeDto.SourceMaterial), out var sourceMaterial))
					{
						expandedVolume.Source = sourceMaterial;
						restoredSourceMaterials.Add(sourceMaterial);
					}

					material = this.bindingStore.CreateExpandedMaterial(expandedVolume);
					restoredExpandedPairs.Add((expandedVolume, material));
				}
				else if (!materialMap.TryGetValue(createMaterialKey(volumeDto.Material), out material))
				{
					this.logWarningForUnrestoredMaterial(volumeDto);
					continue;
				}

				restoredVolumes.Add(this.createBindingVolume(material, volumeDto));
			}
		}
		catch
		{
			foreach (var volume in restoredVolumes)
			{
				volume.Dispose();
			}

			foreach (var pair in restoredExpandedPairs)
			{
				this.bindingStore.ReleaseExpandedMaterial(pair.Material);
			}

			throw;
		}

		this.bindingStore.VolumeFolderDigits.Value = settings.VolumeFolderDigits;
		foreach (var volume in restoredVolumes)
		{
			volume.Material.IsChecked.Value = true;
			this.bindingStore.BindingVolumes.Add(volume);
		}

		foreach (var pair in restoredExpandedPairs)
		{
			pair.ExpandedVolume.IsChecked.Value = true;
		}

		// 復元が確定した後に、元素材を展開に使用した素材としてマークする
		foreach (var restoredSource in restoredSourceMaterials)
		{
			restoredSource.HasBeenUsedForExpansion.Value = true;
		}

		return null;
	}

	/// <summary>
	/// 保存済みの素材を現在の素材ツリー・展開済み巻一覧から特定できなかったことを警告します。
	/// </summary>
	/// <param name="volumeDto">復元できなかった巻の DTO。</param>
	private void logWarningForUnrestoredMaterial(BindingVolumeDto volumeDto)
	{
		this.logger.LogWarning(
			"保存済みの素材が現在の素材ツリーまたは展開済み巻に存在しないため復元しませんでした。ItemType={ItemType}, FullPath={FullPath}, SourcePath={SourcePath}, ArchiveEntryPrefix={ArchiveEntryPrefix}",
			volumeDto.Material.ItemType,
			volumeDto.Material.FullPath,
			volumeDto.Material.SourcePath,
			volumeDto.Material.ArchiveEntryPrefix);
	}

	private static (MaterialItemType, string, string, string) createMaterialKey(MaterialItemDto dto)
		=> (dto.ItemType, dto.FullPath, dto.SourcePath, dto.ArchiveEntryPrefix);

	private void collectMaterials(
		MaterialItem item,
		Dictionary<(MaterialItemType, string, string, string), MaterialItem> map)
	{
		if (item.ItemType != MaterialItemType.Root)
		{
			map.TryAdd((item.ItemType, item.FullPath, item.SourcePath, item.ArchiveEntryPrefix), item);
		}

		foreach (var child in item.Children)
		{
			this.collectMaterials(child, map);
		}
	}

	private BindingVolume createBindingVolume(MaterialItem material, BindingVolumeDto dto)
	{
		var volume = new BindingVolume(material);
		try
		{
			volume.VolumeNumber.Value = dto.VolumeNumber;
			volume.IsBinding.Value = dto.IsBinding;
			volume.HasImageFileNameConflict = dto.HasImageFileNameConflict;
			volume.HasSubFolder = dto.HasSubFolder;
			volume.EpubExtractionError = dto.EpubExtractionError;
			volume.EpubExtractionWarnings = dto.EpubExtractionWarnings;
			volume.EpubExtractionErrorMessage = dto.EpubExtractionErrorMessage;
			applySplitSettings(volume.SplitSettings, dto.SplitSettings);

			foreach (var imageDto in dto.Images)
			{
				var image = volume.AddImage(imageDto.SourceImagePath, imageDto.MaterialFileName);
				image.FileName = imageDto.FileName;
				image.IsSpreadSplitTarget.Value = imageDto.IsSpreadSplitTarget;
				image.Width = imageDto.Width;
				image.Height = imageDto.Height;
				image.SimulatedFileName = imageDto.SimulatedFileName;
				image.SkipImageProcessing = imageDto.SkipImageProcessing;
				image.ProcessStatus = imageDto.ProcessStatus;
				image.ProcessErrorMessage = imageDto.ProcessErrorMessage;
				image.SimulatedNormalizedFileName = imageDto.SimulatedNormalizedFileName;
				image.FileNameNormalizationStatus = imageDto.FileNameNormalizationStatus;
				image.FileNameNormalizationErrorMessage = imageDto.FileNameNormalizationErrorMessage;
				image.HasSuspectedMojibake = imageDto.HasSuspectedMojibake;
				image.SerialNumberPrecedingCharacter = imageDto.SerialNumberPrecedingCharacter;
				image.SplitSide = imageDto.SplitSide;
				image.FilePath = imageDto.FilePath;
				image.ExpandedFileSize = imageDto.ExpandedFileSize;
				image.ExpandedFileLastWriteTimeUtc = imageDto.ExpandedFileLastWriteTimeUtc;

				if (imageDto.SplitSettings is not null)
				{
					var individual = new SplitSettings();
					applySplitSettings(individual, imageDto.SplitSettings);
					image.SplitSettings = individual;
				}
			}

			volume.Inspect();
			return volume;
		}
		catch
		{
			volume.Dispose();
			throw;
		}
	}

	private static void applySplitSettings(SplitSettings target, SplitSettingsDto dto)
	{
		target.SplitOffset.Value = dto.SplitOffset;
		target.PageOrder.Value = dto.PageOrder;
		target.TrimLeft.Value = dto.TrimLeft;
		target.TrimTop.Value = dto.TrimTop;
		target.TrimRight.Value = dto.TrimRight;
		target.TrimBottom.Value = dto.TrimBottom;
	}

	/// <summary>
	/// 巻選択状態の変更により、巻選択の完了状態を無効化します。
	/// VolumeSelectionInitialized は変更しません。
	/// </summary>
	private void invalidateCompletedState()
	{
		this.bindingStore.VolumeSelectionCompleted.Value = false;
	}

	/// <summary>
	/// 指定した MaterialItem を製本対象として選択します。
	/// 選択可能な場合、新しい BindingVolume を作成して BindingStore.BindingVolumes に追加し、
	/// Material.IsChecked を true に設定します。
	/// 既に BindingVolume が存在する場合は、IsChecked が true であることだけを保証します。
	/// </summary>
	/// <param name="material">選択対象の MaterialItem。</param>
	/// <param name="allowSelectionOverride">
	/// 選択不可と判定されたアイテムをOverrideしてよいかどうか。
	/// Material.IsSelectableByDefault == false の場合、このフラグが true なら選択可能になります。
	/// </param>
	/// <exception cref="ArgumentNullException">material が null の場合。</exception>
	public void SelectMaterial(MaterialItem material, bool allowSelectionOverride = false, int? insertIndex = null)
	{
		if (material is null)
		{
			throw new ArgumentNullException(nameof(material));
		}

		// 選択可否を判定
		if (!this.DetermineMaterialSelectability(material, allowSelectionOverride))
		{
			// 選択不可の場合は何もしない（IsChecked も変更しない）
			return;
		}

		// 既に BindingVolume が存在する場合は何もしない（IsChecked は既に true のはず）
		var existingVolume = this.FindBindingVolumeByMaterial(material);
		if (existingVolume is not null)
		{
			// IsChecked が true であることを確認（念のため）
			if (!material.IsChecked.Value)
			{
				material.IsChecked.Value = true;
			}
			return;
		}

		// 新しい BindingVolume を作成
		var newVolume = new BindingVolume(material);

		// VolumeNumberHelper を使用して巻番号を解析
		try
		{
			var sourceType = this.DetermineVolumeNumberSourceType(material);
			var seriesTitle = this.bindingStore.BindingTarget.Value?.Series.Title;
			var parseResult = VolumeNumberHelper.Parse(material.Name, sourceType, seriesTitle);

			// 単巻として明確に解析できた場合のみ巻番号を設定
			if (parseResult.Kind == VolumeNumberParseKind.Single && parseResult.SingleVolume.HasValue)
			{
				newVolume.VolumeNumber.Value = parseResult.SingleVolume.Value;
			}
			else if (material.Type == MaterialSourceType.Archive
				&& material.ItemType == MaterialItemType.Folder
				&& !string.IsNullOrEmpty(material.SourcePath))
			{
				// 自身から取得できない場合のみ、Archive 内部の祖先 Folder 名を近い順に既存 Parse へ渡す
				var segments = (material.ArchiveEntryPrefix ?? string.Empty)
					.Replace('\\', '/')
					.Split('/', StringSplitOptions.RemoveEmptyEntries);

				for (var i = segments.Length - 2; i >= 0; i--)
				{
					var ancestorResult = VolumeNumberHelper.Parse(segments[i], sourceType, seriesTitle);
					if (ancestorResult.Kind == VolumeNumberParseKind.Single && ancestorResult.SingleVolume.HasValue)
					{
						newVolume.VolumeNumber.Value = ancestorResult.SingleVolume.Value;
						break;
					}
				}
			}
			// 上記で取得できない場合は VolumeNumber は null のままにする
		}
		catch
		{
			// VolumeNumberHelper での例外は握り潰さない（巻番号解析失敗は重大）
			newVolume.Dispose();
			throw;
		}

		// 同じ巻番号の展開先由来の巻が存在する場合は、元素材へ切り替えるため論理的に除去する
		this.removeExpandedBindingVolumesByVolumeNumber(newVolume.VolumeNumber.Value);

		// BindingVolumes へ挿入
		try
		{
			if (insertIndex.HasValue)
			{
				// D&D による明示的な位置指定
				var index = Math.Clamp(insertIndex.Value, 0, this.bindingStore.BindingVolumes.Count);
				this.bindingStore.BindingVolumes.Insert(index, newVolume);
			}
			else
			{
				this.bindingStore.InsertBindingVolumeInOrder(newVolume);
			}
		}
		catch
		{
			// BindingVolumes への追加に失敗した場合はクリーンアップ
			newVolume.Dispose();
			throw;
		}

		// 成功したので IsChecked を true に設定
		material.IsChecked.Value = true;
		this.invalidateCompletedState();

	}

	/// <summary>
	/// BindingStore.BindingVolumes 内の BindingVolume を指定された位置へ移動します。
	/// </summary>
	/// <param name="bindingVolume">移動対象の BindingVolume。</param>
	/// <param name="newIndex">移動先のインデックス。</param>
	/// <exception cref="ArgumentNullException">bindingVolume が null の場合。</exception>
	public void MoveBindingVolume(BindingVolume bindingVolume, int newIndex)
	{
		if (bindingVolume is null)
		{
			throw new ArgumentNullException(nameof(bindingVolume));
		}

		// BindingStore.BindingVolumes 内に bindingVolume が存在するかを ReferenceEquals で確認
		int currentIndex = -1;
		for (int i = 0; i < this.bindingStore.BindingVolumes.Count; i++)
		{
			if (ReferenceEquals(this.bindingStore.BindingVolumes[i], bindingVolume))
			{
				currentIndex = i;
				break;
			}
		}

		// 存在しない場合は例外を送出
		if (currentIndex < 0)
		{
			throw new ArgumentException(
				$"指定された BindingVolume は BindingStore.BindingVolumes に含まれていません。",
				nameof(bindingVolume));
		}

		// 同じ位置への移動は何もしない
		if (currentIndex == newIndex)
		{
			return;
		}

		// 境界チェック（ObservableCollections/ObservableList の自然なAPI契約に従う）
		if (newIndex < 0 || newIndex >= this.bindingStore.BindingVolumes.Count)
		{
			throw new ArgumentOutOfRangeException(
				nameof(newIndex),
				$"インデックスは 0 以上 {this.bindingStore.BindingVolumes.Count - 1} 以下である必要があります。");
		}

		// Remove → Insert で同一インスタンスを維持（ObservableList に正式な Move API がない場合の標準パターン）
		this.bindingStore.BindingVolumes.RemoveAt(currentIndex);
		this.bindingStore.BindingVolumes.Insert(newIndex, bindingVolume);
		this.invalidateCompletedState();
	}

	/// <summary>
	/// Root 直下の実素材を物理削除し、成功後に BindingStore から除去します。
	/// 削除対象は Folder / Archive / Epub のいずれかである必要があります。
	/// </summary>
	/// <param name="material">削除対象の MaterialItem。Root 直下の Folder / Archive / Epub である必要があります。</param>
	/// <param name="sendToRecycleBin">
	/// true の場合、Windows のごみ箱へ移動します。
	/// false の場合、完全削除します。
	/// </param>
	/// <returns>物理削除と BindingStore からの除去が成功した場合は true。失敗した場合は false。</returns>
	/// <exception cref="ArgumentNullException">material が null の場合。</exception>
	/// <exception cref="InvalidOperationException">
	/// material.CanDeleteMaterial が false、
	/// または material が BindingStore.Materials の Root 直下に存在しない、
	/// または material.ItemType が削除対象外の場合。
	/// </exception>
	public async ValueTask<bool> DeleteMaterialAsync(MaterialItem material, bool sendToRecycleBin)
	{
		// null チェック
		if (material is null)
		{
			throw new ArgumentNullException(nameof(material));
		}

		// CanDeleteMaterial チェック
		if (!material.CanDeleteMaterial)
		{
			throw new InvalidOperationException(
				"指定された MaterialItem は削除対象ではありません。CanDeleteMaterial が false です。");
		}

		// ItemType の安全側確認
		if (material.ItemType != MaterialItemType.Folder
			&& material.ItemType != MaterialItemType.Archive
			&& material.ItemType != MaterialItemType.Epub)
		{
			throw new InvalidOperationException(
				$"指定された MaterialItem の ItemType ({material.ItemType}) は削除対象ではありません。");
		}

		// BindingStore.Materials 内の各 Root を検索し、ReferenceEquals で対象 material の直接の子を確認
		MaterialItem? parentRoot = null;
		int materialIndexInRoot = -1;

		foreach (var root in this.bindingStore.Materials)
		{
			for (int i = 0; i < root.Children.Count; i++)
			{
				if (ReferenceEquals(root.Children[i], material))
				{
					parentRoot = root;
					materialIndexInRoot = i;
					break;
				}
			}

			if (parentRoot is not null)
			{
				break;
			}
		}

		// 見つからない場合は例外を送出
		if (parentRoot is null || materialIndexInRoot < 0)
		{
			throw new InvalidOperationException(
				"指定された MaterialItem は BindingStore.Materials の Root 直下に存在しません。");
		}

		// 物理削除前に、対象素材から作成された全ての BindingVolume を解除する（Work 削除を含む）
		foreach (var volume in this.FindBindingVolumesForDeletion(material))
		{
			await this.unselectMaterialForDeletionAsync(volume.Material);
		}

		// アーカイブの場合は、物理削除前にキャッシュ削除用のキーを取得する
		MangaSource? materialSource = null;
		if (material.ItemType == MaterialItemType.Archive)
		{
			var bindingTarget = this.bindingStore.BindingTarget.Value
				?? throw new InvalidOperationException("アーカイブキャッシュの削除には BindingStore.BindingTarget が必要です。");
			materialSource = bindingTarget.Series.Sources.FirstOrDefault(s => s.Role == FolderRole.Material)
				?? throw new InvalidOperationException("素材フォルダ(FolderRole.Material)の MangaSource が見つかりません。");
		}

		// 物理削除（完全削除またはごみ箱）
		try
		{
			if (sendToRecycleBin)
			{
				// ごみ箱へ移動（Folder / Archive / Epub の判別は FileSystemHelper 側で行う）
				FileSystemHelper.SendToRecycleBin(material.SourcePath);
			}
			else
			{
				// 完全削除
				switch (material.ItemType)
				{
					case MaterialItemType.Folder:
						Directory.Delete(material.SourcePath, recursive: true);
						break;

					case MaterialItemType.Archive:
					case MaterialItemType.Epub:
						File.Delete(material.SourcePath);
						break;
				}
			}
		}
		catch (IOException)
		{
			// 物理削除失敗時は Store を一切変更しない
			return false;
		}
		catch (UnauthorizedAccessException)
		{
			// 物理削除失敗時は Store を一切変更しない
			return false;
		}

		// アーカイブの場合は DB キャッシュも削除する
		if (materialSource is not null)
		{
			try
			{
				await this.archiveRepository.DeleteArchiveAsync(materialSource.SourceId, material.SourcePath, CancellationToken.None);
				this.logger.LogInformation(
					"アーカイブキャッシュを削除しました。SourceId={SourceId}, ArchivePath={ArchivePath}",
					materialSource.SourceId,
					material.SourcePath);
			}
			catch (Exception ex)
			{
				this.logger.LogError(
					ex,
					"アーカイブキャッシュの削除に失敗しました。SourceId={SourceId}, ArchivePath={ArchivePath}",
					materialSource.SourceId,
					material.SourcePath);
				throw;
			}
		}

		// 物理削除成功後、BindingStore を更新

		// 1. 素材ツリーから除去
		parentRoot.Children.RemoveAt(materialIndexInRoot);

		// 2. この素材を参照する Source を解除し、Material を Dispose（子ノードを所有している場合も含め）
		this.bindingStore.ClearSourceReferences(material);
		material.Dispose();

		// 3. 成功を返す
		return true;
	}

	/// <summary>
	/// 削除対象素材から作成された BindingVolume を BindingVolumes 全件から特定します。
	/// Material.SourcePath を大文字小文字を区別せず比較し、Folder の場合は配下のパスも対象にします。
	/// </summary>
	/// <param name="material">削除対象の MaterialItem。</param>
	/// <returns>削除対象の BindingVolume。</returns>
	public IReadOnlyList<BindingVolume> FindBindingVolumesForDeletion(MaterialItem material)
	{
		ArgumentNullException.ThrowIfNull(material);

		var targetPath = Path.TrimEndingDirectorySeparator(material.SourcePath);
		var isFolder = material.ItemType == MaterialItemType.Folder;

		return this.bindingStore.BindingVolumes
			.Where(v =>
			{
				var path = Path.TrimEndingDirectorySeparator(v.Material.SourcePath);
				if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}

				return isFolder
					&& (path.StartsWith(targetPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
						|| path.StartsWith(targetPath + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
			})
			.ToList();
	}

	/// <summary>
	/// BindingVolume を BindingVolumes から論理的に除去し、Dispose と Material.IsChecked の解除を行います。
	/// 展開済み巻用に生成された MaterialItem は BindingStore へ解放を依頼し、対応する ExpandedVolume の選択状態も解除されます。
	/// 物理フォルダ・ExpandedVolumes・元素材（Source）は変更・破棄しません。
	/// </summary>
	private void removeBindingVolumeLogically(BindingVolume volume)
	{
		var material = volume.Material;
		this.bindingStore.BindingVolumes.Remove(volume);
		volume.Dispose();
		material.IsChecked.Value = false;
		this.bindingStore.ReleaseExpandedMaterial(material);
	}

	/// <summary>
	/// 指定した巻番号の展開先由来の BindingVolume をすべて論理的に除去します。
	/// </summary>
	private void removeExpandedBindingVolumesByVolumeNumber(decimal? volumeNumber)
	{
		if (volumeNumber is null)
		{
			return;
		}

		var targets = this.bindingStore.BindingVolumes
			.Where(v => v.Material.Type == MaterialSourceType.ExpandedFolder
				&& v.VolumeNumber.Value == volumeNumber)
			.ToList();

		foreach (var target in targets)
		{
			this.removeBindingVolumeLogically(target);
		}
	}

	/// <summary>
	/// 展開先作品フォルダ直下の巻フォルダを走査し、ExpandedVolumes を差分更新します。
	/// 既存の ExpandedVolume は同一インスタンスを保持し、全巻の画像数・サイズを最新値へ更新します。
	/// 初期化時と展開済み巻追加Dialog表示前の両方から呼び出されます。
	/// </summary>
	public async ValueTask SyncExpandedVolumesAsync(CancellationToken cancellationToken = default)
	{
		var seriesFolderPath = this.bindingStore.ExpandedSeriesFolderPath.Value;

		var scannedFolders = await Task.Run(
			() => ExpandedVolumeFolderScanner.ScanSeriesFolder(seriesFolderPath, cancellationToken),
			cancellationToken);

		this.syncExpandedVolumes(scannedFolders);
	}

	/// <summary>
	/// フォルダ走査の結果を使用して、ExpandedVolumes を巻番号順に差分更新します。
	/// 同一パスの既存 ExpandedVolume は再利用し、画像数とサイズのみ更新します（IsChecked と Source は維持）。
	/// 存在しなくなった、または画像が0件になった巻は ExpandedVolumes から除外して Dispose します。
	/// </summary>
	/// <param name="scannedFolders">走査で見つかった巻フォルダの情報。</param>
	private void syncExpandedVolumes(List<ScannedExpandedFolder> scannedFolders)
	{
		var currentPaths = new HashSet<string>(
			scannedFolders.Select(folder => folder.Path),
			StringComparer.OrdinalIgnoreCase);

		foreach (var expandedVolume in this.bindingStore.ExpandedVolumes.ToList())
		{
			if (currentPaths.Contains(expandedVolume.FullPath))
			{
				continue;
			}

			this.bindingStore.ExpandedVolumes.Remove(expandedVolume);
			expandedVolume.Dispose();
		}

		foreach (var folder in scannedFolders)
		{
			this.bindingStore.AddOrUpdateExpandedVolume(
				folder.Name,
				folder.Path,
				folder.VolumeNumber,
				folder.FileCount,
				folder.TotalBytes);

			// 製本対象として使用中の展開済み巻用 MaterialItem も、再走査した最新の画像数・サイズへ合わせる
			foreach (var volume in this.bindingStore.BindingVolumes)
			{
				var material = volume.Material;
				if (material.Type == MaterialSourceType.ExpandedFolder
					&& string.Equals(material.FullPath, folder.Path, StringComparison.OrdinalIgnoreCase))
				{
					material.FileCount = folder.FileCount;
					material.TotalImageBytes = folder.TotalBytes;
					volume.NotifyMaterialChanged();
				}
			}
		}
	}

	/// <summary>
	/// 展開済み巻選択Dialogの表示用に、ExpandedVolumes のチェック状態を BindingVolumes の選択状態へ同期し、巻番号昇順の一覧を返します。
	/// 展開済み巻が1件も選択されていない場合はすべてチェックし、選択済みがある場合はその巻のみチェックします。
	/// </summary>
	public IReadOnlyList<ExpandedVolume> PrepareExpandedVolumeSelection()
	{
		var hasExpandedVolume = this.bindingStore.BindingVolumes
			.Any(v => v.Material.Type == MaterialSourceType.ExpandedFolder);

		foreach (var expandedVolume in this.bindingStore.ExpandedVolumes)
		{
			expandedVolume.IsChecked.Value = !hasExpandedVolume
				|| this.findBindingVolumeByExpandedVolume(expandedVolume) is not null;
		}

		return this.bindingStore.ExpandedVolumes.ToList();
	}

	/// <summary>
	/// チェックされた展開済み巻の追加により置換される、元素材由来の既存巻を検出します。
	/// BindingVolumes は変更しません。
	/// </summary>
	public IReadOnlyList<ExpandedVolumeReplacement> FindExpandedVolumeReplacements()
	{
		var replacements = new List<ExpandedVolumeReplacement>();

		foreach (var expandedVolume in this.bindingStore.ExpandedVolumes)
		{
			if (!expandedVolume.IsChecked.Value || this.findBindingVolumeByExpandedVolume(expandedVolume) is not null)
			{
				continue;
			}

			var number = expandedVolume.VolumeNumber;
			var replaced = this.bindingStore.BindingVolumes
				.Where(v => v.Material.Type != MaterialSourceType.ExpandedFolder
					&& v.VolumeNumber.Value == number)
				.Select(v => v.Material)
				.ToList();

			if (replaced.Count > 0)
			{
				replacements.Add(new ExpandedVolumeReplacement(expandedVolume, replaced));
			}
		}

		return replacements;
	}

	/// <summary>
	/// ExpandedVolumes のチェック状態を BindingVolumes へ反映します。
	/// チェックされた巻は ExpandedVolume.CreateMaterial() で生成した MaterialItem で追加し、同じ巻番号の元素材由来の巻はすべて置換します。
	/// チェックが外された展開済み巻由来の巻は論理的に除去します。物理フォルダ・ExpandedVolumes・Source は変更しません。
	/// Source が null の場合も巻番号を理由に元素材を Source へ設定しません。
	/// </summary>
	public void ApplyExpandedVolumeSelection()
	{
		foreach (var expandedVolume in this.bindingStore.ExpandedVolumes.ToList())
		{
			var existing = this.findBindingVolumeByExpandedVolume(expandedVolume);

			if (!expandedVolume.IsChecked.Value)
			{
				if (existing is not null)
				{
					this.removeBindingVolumeLogically(existing);
					this.invalidateCompletedState();
				}

				continue;
			}

			if (existing is not null)
			{
				continue;
			}

			var number = expandedVolume.VolumeNumber;
			var originals = this.bindingStore.BindingVolumes
				.Where(v => v.Material.Type != MaterialSourceType.ExpandedFolder
					&& v.VolumeNumber.Value == number)
				.ToList();
			foreach (var original in originals)
			{
				this.removeBindingVolumeLogically(original);
			}

			var material = this.bindingStore.CreateExpandedMaterial(expandedVolume);
			var newVolume = new BindingVolume(material);
			try
			{
				material.IsChecked.Value = true;
				newVolume.VolumeNumber.Value = number;
				this.bindingStore.InsertBindingVolumeInOrder(newVolume);
			}
			catch
			{
				newVolume.Dispose();
				this.bindingStore.ReleaseExpandedMaterial(material);
				throw;
			}

			this.invalidateCompletedState();
		}
	}

	/// <summary>
	/// 指定した ExpandedVolume を現在の入力素材とする BindingVolume を検索します。
	/// ExpandedVolume と MaterialItem は別の型のため、FullPath を OrdinalIgnoreCase で比較します。
	/// </summary>
	/// <param name="expandedVolume">検索対象の ExpandedVolume。</param>
	/// <returns>見つかった BindingVolume、見つからない場合は null。</returns>
	private BindingVolume? findBindingVolumeByExpandedVolume(ExpandedVolume expandedVolume)
	{
		foreach (var volume in this.bindingStore.BindingVolumes)
		{
			var material = volume.Material;
			if (material.Type == MaterialSourceType.ExpandedFolder
				&& string.Equals(material.FullPath, expandedVolume.FullPath, StringComparison.OrdinalIgnoreCase))
			{
				return volume;
			}
		}

		return null;
	}

	/// <summary>
	/// 指定した MaterialItem を参照する BindingVolume を BindingStore.BindingVolumes から検索します。
	/// ReferenceEquals で同一インスタンスを判定します。
	/// </summary>
	/// <param name="material">検索対象の MaterialItem。</param>
	/// <returns>見つかった BindingVolume、見つからない場合は null。</returns>
	private BindingVolume? FindBindingVolumeByMaterial(MaterialItem material)
	{
		foreach (var volume in this.bindingStore.BindingVolumes)
		{
			if (ReferenceEquals(volume.Material, material))
			{
				return volume;
			}
		}

		return null;
	}

	/// <summary>
	/// MaterialItem の素材由来から VolumeNumberSourceType を決定します。
	/// </summary>
	/// <param name="material">対象の素材。</param>
	/// <returns>素材由来に対応する VolumeNumberSourceType。</returns>
	private VolumeNumberSourceType DetermineVolumeNumberSourceType(MaterialItem material)
	{
		// ItemType に基づいて判定（ArchiveEntryPrefix ではなく）
		// Archive 内部の Folder ノードも ItemType == Folder なら Folder として扱う
		return material.ItemType switch
		{
			MaterialItemType.Folder => VolumeNumberSourceType.Folder,
			MaterialItemType.Archive => VolumeNumberSourceType.Archive,
			MaterialItemType.Epub => VolumeNumberSourceType.Epub,
			_ => VolumeNumberSourceType.Folder, // デフォルトは Folder
		};
	}

	/// <summary>
	/// MaterialItem が現在選択可能な状態かどうかを判定します。
	/// </summary>
	/// <param name="material">判定対象の素材。</param>
	/// <param name="allowSelectionOverride">選択不可判定をOverrideしてよいかどうか。</param>
	/// <returns>選択可能な場合は true。</returns>
	private bool DetermineMaterialSelectability(MaterialItem material, bool allowSelectionOverride = false)
	{
		// Root は常に選択不可
		if (material.ItemType == MaterialItemType.Root)
		{
			return false;
		}

		// Archive 本体は常に選択不可
		if (material.ItemType == MaterialItemType.Archive)
		{
			return false;
		}

		// IsSelectableByDefault == true なら常に選択可能
		if (material.IsSelectableByDefault)
		{
			return true;
		}

		// IsSelectableByDefault == false で allowSelectionOverride == true なら選択可能
		return allowSelectionOverride;
	}

	/// <summary>
	/// MaterialItemDto を MaterialItem へ再帰的に変換します。
	/// 各ノードの元素材入力元種別（OriginalSourceType）を、
	/// 親の種別と現在のノードの種別から確定します。
	/// </summary>
	/// <param name="dto">変換元の DTO。</param>
	/// <param name="isDirectChildOfRoot">Root の直下かどうか。</param>
	/// <param name="parentSourceType">親ノードの元素材入力元種別。Root の場合は null。</param>
	/// <returns>変換後の MaterialItem。</returns>
	private MaterialItem ConvertMaterialItemDtoToMaterialItem(
		MaterialItemDto dto,
		bool isDirectChildOfRoot = false,
		MaterialSourceType? parentSourceType = null)
	{
		// 元素材入力元種別（OriginalSourceType）を確定
		MaterialSourceType originalSourceType;

		// 親が Archive 配下の場合、子は ItemType が Folder でも Archive 由来
		if (parentSourceType == MaterialSourceType.Archive)
		{
			originalSourceType = MaterialSourceType.Archive;
		}
		// 親が Archive ではなく、現在のノードが Archive の場合
		else if (dto.ItemType == MaterialItemType.Archive)
		{
			originalSourceType = MaterialSourceType.Archive;
		}
		// 現在のノードが Epub の場合
		else if (dto.ItemType == MaterialItemType.Epub)
		{
			originalSourceType = MaterialSourceType.Epub;
		}
		// それ以外（Folder または Root）は Folder
		else
		{
			originalSourceType = MaterialSourceType.Folder;
		}

		// CanEnableSelectionOverride の判定
		var canEnableSelectionOverride =
			dto.ItemType != MaterialItemType.Root
			&& dto.ItemType != MaterialItemType.Archive
			&& dto.ItemType != MaterialItemType.NestedArchive
			&& !dto.IsSelectableByDefault;

		// CanDeleteMaterial の判定
		var canDeleteMaterial =
			isDirectChildOfRoot
			&& (
				dto.ItemType == MaterialItemType.Folder
				|| dto.ItemType == MaterialItemType.Archive
				|| dto.ItemType == MaterialItemType.Epub);

		var materialItem = new MaterialItem(
			itemType: dto.ItemType,
			originalSourceType: originalSourceType,
			name: dto.Name,
			fullPath: dto.FullPath,
			fileSizeText: dto.FileSizeText,
			fileSizeBytes: dto.FileSizeBytes,
			fileCount: dto.FileCount,
			totalImageBytes: dto.TotalImageBytes,
			sourcePath: dto.SourcePath,
			archiveEntryPrefix: dto.ArchiveEntryPrefix,
			isSelectableByDefault: dto.IsSelectableByDefault,
			selectionDisabledReason: dto.SelectionDisabledReason,
			canEnableSelectionOverride: canEnableSelectionOverride,
			canDeleteMaterial: canDeleteMaterial);

		// 子を再帰的に変換
		// Root の場合だけ isDirectChildOfRoot = true を渡す
		// 親の SourceType は、Archive 配下の判定に使用するため引き継ぐ
		var childIsDirectChildOfRoot = dto.ItemType == MaterialItemType.Root;
		var childParentSourceType = dto.ItemType == MaterialItemType.Archive
			? MaterialSourceType.Archive
			: parentSourceType;

		foreach (var childDto in dto.Children)
		{
			var childMaterialItem = this.ConvertMaterialItemDtoToMaterialItem(
				childDto,
				childIsDirectChildOfRoot,
				childParentSourceType);
			materialItem.Children.Add(childMaterialItem);
		}

		return materialItem;
	}

	/// <summary>
	/// 巻フォルダ名の桁数を初期化します。
	/// MaxVolumeDigits に基づいて、適切な桁数を設定します。
	/// </summary>
	/// <param name="series">対象作品。</param>
	private void initializeVolumeFolderDigits(MangaSeries series)
	{
		this.bindingStore.VolumeFolderDigits.Value =
			Math.Max(2, series.MaxVolumeDigits);
	}

	/// <summary>
	/// 巻選択工程から次へ進めるかを検証します。
	/// </summary>
	/// <returns>検証結果。</returns>
	public VolumeSelectionValidationResult ValidateVolumeSelection()
	{
		// 呼び出し時だけ Scope を生成して BindingManager へ委譲する
		using var scope = this.serviceScopeFactory.CreateScope();
		var bindingManager = scope.ServiceProvider.GetRequiredService<BindingManager>();
		var result = bindingManager.ValidateVolumeSelection(bindingVolumesOnly: false);

		// 展開先に実在しない展開先由来の巻は、すべて論理的に除外する
		if (result.Error == VolumeSelectionValidationError.ExpandedVolumeFolderMissing)
		{
			foreach (var volume in result.MissingExpandedBindingVolumes)
			{
				this.removeBindingVolumeLogically(volume);
			}

			this.invalidateCompletedState();
		}

		return result;
	}
}
