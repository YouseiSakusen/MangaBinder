namespace MangaBinder.Bindings;

/// <summary>
/// アーカイブ内で検出した NestedArchive（アーカイブ内のアーカイブファイル）を表すDTO。
/// フォルダではないため <see cref="ArchiveFolderItem"/> とは別に保持します。
/// </summary>
public class NestedArchiveItem
{
	/// <summary>
	/// アーカイブ内でのファイルのエントリパス（/ 区切り）を取得または設定します。
	/// 例: "01-05/01/chapter01.rar"
	/// </summary>
	public string EntryPath { get; init; } = string.Empty;

	/// <summary>
	/// 格納先フォルダのエントリパスを取得または設定します。
	/// アーカイブ直下に存在する場合は空文字列です。
	/// </summary>
	public string ParentEntryPath { get; init; } = string.Empty;
}
