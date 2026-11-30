using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace HalationGhost.Wpf.Ui.Shell;

/// <summary>
/// Windows で関連付けされたファイルのアイコンを取得し、拡張子単位でキャッシュするクラスです。
/// アプリケーション全体で1インスタンスを共有する前提です。
/// </summary>
public class ShellIconCache
{
	/// <summary>SHGetFileInfo: アイコンを取得します。</summary>
	private const uint SHGFI_ICON = 0x00000100;

	/// <summary>SHGetFileInfo: 小さいアイコンを取得します。</summary>
	private const uint SHGFI_SMALLICON = 0x00000001;

	/// <summary>SHGetFileInfo: 実ファイルにアクセスせず、指定したファイル属性を使用します。</summary>
	private const uint SHGFI_USEFILEATTRIBUTES = 0x00000010;

	/// <summary>通常のファイル属性です。</summary>
	private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

	/// <summary>拡張子（ドット付き）をキーとしたアイコンのキャッシュです。</summary>
	private readonly Dictionary<string, BitmapSource> iconCache =
		new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// 指定した拡張子に関連付けされた小さいアイコンを取得します。
	/// キャッシュ済みの場合はキャッシュから返し、未登録の場合のみ Windows Shell から取得して登録します。
	/// </summary>
	/// <param name="extension">拡張子（例: ".rar" または "rar"）。</param>
	/// <returns>Freeze 済みのアイコン画像。</returns>
	/// <exception cref="ArgumentException">拡張子が null または空白の場合。</exception>
	/// <exception cref="InvalidOperationException">アイコンを取得できなかった場合。</exception>
	public BitmapSource GetIcon(string extension)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(extension);

		var normalizedExtension = this.normalizeExtension(extension);

		if (this.iconCache.TryGetValue(normalizedExtension, out var cachedIcon))
		{
			return cachedIcon;
		}

		var icon = this.loadIconFromShell(normalizedExtension);
		this.iconCache[normalizedExtension] = icon;

		return icon;
	}

	/// <summary>
	/// 拡張子をドット付き形式へ正規化します。
	/// </summary>
	private string normalizeExtension(string extension)
		=> extension.StartsWith('.') ? extension : $".{extension}";

	/// <summary>
	/// Windows Shell から拡張子の関連付けアイコンを取得し、BitmapSource へ変換します。
	/// </summary>
	private BitmapSource loadIconFromShell(string normalizedExtension)
	{
		var shellFileInfo = new SHFILEINFO();

		var result = SHGetFileInfo(
			normalizedExtension,
			FILE_ATTRIBUTE_NORMAL,
			ref shellFileInfo,
			(uint)Marshal.SizeOf<SHFILEINFO>(),
			SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);

		if (result == IntPtr.Zero || shellFileInfo.hIcon == IntPtr.Zero)
		{
			throw new InvalidOperationException($"拡張子 {normalizedExtension} の関連付けアイコンを取得できませんでした。");
		}

		try
		{
			var bitmapSource = Imaging.CreateBitmapSourceFromHIcon(
				shellFileInfo.hIcon,
				Int32Rect.Empty,
				BitmapSizeOptions.FromEmptyOptions());
			bitmapSource.Freeze();

			return bitmapSource;
		}
		finally
		{
			// BitmapSource 生成後は HICON が不要になるため、必ず解放する
			DestroyIcon(shellFileInfo.hIcon);
		}
	}

	/// <summary>
	/// SHGetFileInfo が返すファイル情報です。
	/// </summary>
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct SHFILEINFO
	{
		/// <summary>アイコンのハンドル。</summary>
		public IntPtr hIcon;

		/// <summary>システムイメージリスト内のアイコンのインデックス。</summary>
		public int iIcon;

		/// <summary>ファイルの属性。</summary>
		public uint dwAttributes;

		/// <summary>表示名。</summary>
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
		public string szDisplayName;

		/// <summary>ファイルの種類名。</summary>
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
		public string szTypeName;
	}

	/// <summary>
	/// ファイルに関連付けされた情報を取得します。
	/// </summary>
	[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr SHGetFileInfo(
		string pszPath,
		uint dwFileAttributes,
		ref SHFILEINFO psfi,
		uint cbFileInfo,
		uint uFlags);

	/// <summary>
	/// アイコンハンドルを破棄します。
	/// </summary>
	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DestroyIcon(IntPtr hIcon);
}
