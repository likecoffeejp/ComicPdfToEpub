using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace ComicPdfToEpub;

public class EpubPageData
{
    public int PageNumber { get; set; }
    public string FileName { get; set; } = string.Empty;
    public byte[] ImageBytes { get; set; } = [];
    public int Width { get; set; }
    public int Height { get; set; }
}

public static class EpubBuilder
{
    public static void BuildFixedLayoutEpub(
        string outputPath,
        string title,
        string author,
        string publisher,
        List<EpubPageData> pages,
        bool isRtl,
        string? titleKana = null,
        string? authorKana = null)
    {
        if (pages == null || pages.Count == 0)
        {
            throw new ArgumentException("ePubに出力するページデータが空です。");
        }

        string tempPath = outputPath + ".tmp";
        string bookUuid = Guid.NewGuid().ToString();
        string bookId = $"urn:uuid:{bookUuid}";

        string escapedTitle = SecurityElement.Escape(title) ?? "Untitled";
        string escapedTitleKana = SecurityElement.Escape(string.IsNullOrWhiteSpace(titleKana) ? title : titleKana) ?? escapedTitle;
        string escapedAuthor = SecurityElement.Escape(author) ?? string.Empty;
        string escapedAuthorKana = SecurityElement.Escape(string.IsNullOrWhiteSpace(authorKana) ? author : authorKana) ?? escapedAuthor;
        string escapedPublisher = SecurityElement.Escape(publisher) ?? string.Empty;

        string direction = isRtl ? "rtl" : "ltr";
        string writingMode = isRtl ? "horizontal-rl" : "horizontal-lr";
        string defaultSpread = isRtl ? "page-spread-right" : "page-spread-left";
        string svgClass = isRtl ? "rightpage" : "leftpage";

        int origWidth = pages[0].Width;
        int origHeight = pages[0].Height;

        try
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);

            using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create))
            {
                // 1. mimetype (ePub仕様上、必ず先頭かつ無圧縮で格納)
                var mimeEntry = archive.CreateEntry("mimetype", CompressionLevel.NoCompression);
                using (var writer = new StreamWriter(mimeEntry.Open(), new UTF8Encoding(false)))
                {
                    writer.Write("application/epub+zip");
                }

                // 2. META-INF/container.xml
                WriteTextEntry(archive, "META-INF/container.xml", """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles>
                        <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                      </rootfiles>
                    </container>
                    """);

                // 3. OEBPS/styles/fixed.css (nodo-epub-maker 1.9 準拠)
                WriteTextEntry(archive, "OEBPS/styles/fixed.css", """
                    @charset "UTF-8";

                    html,
                    body {
                      margin: 0;
                      padding: 0;
                      font-size: 0;
                    }
                    svg {
                      margin: 0;
                      padding: 0;
                    }
                    svg.rightpage{
                      padding-left:0px;
                    }
                    svg.leftpage{
                      padding-right:0px;
                    }
                    svg.centerpage{
                      padding-left:0px;
                      padding-right:0px;
                    }
                    div.vertiscrolld img{
                      height:100%;
                    }
                    img.vertiscrolli{
                      display: block;
                    }
                    """);

                // 4. 画像と各ページのXHTMLを格納
                var manifestImages = new StringBuilder();
                var manifestXhtmls = new StringBuilder();
                var spineItems = new StringBuilder();

                for (int i = 0; i < pages.Count; i++)
                {
                    var page = pages[i];
                    string ext = Path.GetExtension(page.FileName);
                    if (string.IsNullOrEmpty(ext)) ext = ".jpg";

                    string imageName = $"image-{i:D4}{ext}";
                    string xhtmlName = $"b_{i:D4}.xhtml";
                    string imgId = (i == 0) ? "cover" : $"image-{i:D4}";
                    string pageId = $"b_{i:D4}";

                    var imgEntry = archive.CreateEntry($"OEBPS/images/{imageName}", CompressionLevel.NoCompression);
                    using (var imgStream = imgEntry.Open())
                    {
                        imgStream.Write(page.ImageBytes, 0, page.ImageBytes.Length);
                    }

                    // nodo-epub-maker 1.9 と同一の XHTML 構造
                    string xhtml = $"""
                        <?xml version="1.0" encoding="UTF-8"?>
                        <!DOCTYPE html>
                        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="ja">
                        <head>
                        <meta charset="UTF-8"/>
                        <title>{escapedTitle}</title>
                        <link rel="stylesheet" type="text/css" href="../styles/fixed.css"/>
                        <meta name="viewport" content="width={page.Width}, height={page.Height}"/>
                        </head>
                        <body>
                        <div id="top">
                        <svg class="{svgClass}" xmlns="http://www.w3.org/2000/svg" version="1.1"
                         xmlns:xlink="http://www.w3.org/1999/xlink"
                         width="100%" height="100%" viewBox="0 0 {page.Width} {page.Height}">
                        <image width="{page.Width}" height="{page.Height}" xlink:href="../images/{imageName}"/>
                        </svg>
                        </div>
                        </body>
                        </html>
                        """;
                    WriteTextEntry(archive, $"OEBPS/text/{xhtmlName}", xhtml);

                    string mediaType = ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                    if (i == 0)
                    {
                        manifestImages.AppendLine($"""<item id="cover" href="images/{imageName}" properties="cover-image" media-type="{mediaType}" />""");
                    }
                    else
                    {
                        manifestImages.AppendLine($"""<item id="{imgId}" href="images/{imageName}" media-type="{mediaType}" />""");
                    }

                    manifestXhtmls.AppendLine($"""<item id="{pageId}" href="text/{xhtmlName}" properties="svg" media-type="application/xhtml+xml" />""");
                    spineItems.AppendLine($"""<itemref idref="{pageId}" properties="{defaultSpread}"/>""");
                }

                // 5. OEBPS/toc.xhtml (EPUB3 ナビゲーション)
                string tocXhtml = $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE html>
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="ja">
                    <head>
                      <meta charset="UTF-8"/>
                      <title>{escapedTitle}</title>
                    </head>
                    <body>
                      <nav epub:type="toc" id="toc">
                        <h1>目次</h1>
                        <ol>
                          <li><a href="text/b_0000.xhtml">表紙</a></li>
                        </ol>
                      </nav>
                      <nav epub:type="landmarks" hidden="">
                        <ol>
                          <li><a epub:type="cover" href="text/b_0000.xhtml">表紙</a></li>
                        </ol>
                      </nav>
                    </body>
                    </html>
                    """;
                WriteTextEntry(archive, "OEBPS/toc.xhtml", tocXhtml);

                // 6. OEBPS/toc.ncx (EPUB2 互換目次)
                string tocNcx = $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
                      <head>
                        <meta name="dtb:uid" content="{bookId}"/>
                        <meta name="dtb:depth" content="1"/>
                        <meta name="dtb:totalPageCount" content="0"/>
                        <meta name="dtb:maxPageNumber" content="0"/>
                      </head>
                      <docTitle>
                        <text>{escapedTitle}</text>
                      </docTitle>
                      <navMap>
                        <navPoint id="navPoint-1" playOrder="1">
                          <navLabel>
                            <text>表紙</text>
                          </navLabel>
                          <content src="text/b_0000.xhtml"/>
                        </navPoint>
                      </navMap>
                    </ncx>
                    """;
                WriteTextEntry(archive, "OEBPS/toc.ncx", tocNcx);

                // 7. OEBPS/content.opf (nodo-epub-maker 1.9 準拠メタデータ・構成)
                string authorBlock = string.IsNullOrWhiteSpace(escapedAuthor)
                    ? string.Empty
                    : $"""
                      <!-- AUTHOR -->
                      <dc:creator id="creator1">{escapedAuthor}</dc:creator>
                      <meta refines="#creator1" property="role" scheme="marc:relators">aut</meta>
                      <meta refines="#creator1" property="file-as">{escapedAuthorKana}</meta>
                      <meta refines="#creator1" property="alternate-script" xml:lang="ja-kana-jp">{escapedAuthorKana}</meta>
                      <meta refines="#creator1" property="display-seq">1</meta>
                      """;

                string publisherBlock = string.IsNullOrWhiteSpace(escapedPublisher)
                    ? string.Empty
                    : $"""
                      <!-- PUBLISHER -->
                      <dc:publisher>{escapedPublisher}</dc:publisher>
                      """;

                string modifiedDate = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                string contentOpf = $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0" xml:lang="ja" unique-identifier="pub-id" prefix="rendition: http://www.idpf.org/vocab/rendition/#">
                    <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <!-- TITLE -->
                    <dc:title id="title">{escapedTitle}</dc:title>
                    <meta refines="#title" property="file-as">{escapedTitleKana}</meta>
                    {authorBlock}
                    {publisherBlock}
                    <!-- LANGUAGE -->
                    <dc:language>ja</dc:language>

                    <!-- FILE ID -->
                    <dc:identifier id="pub-id">{bookId}</dc:identifier>

                    <!-- MODIFIED DATE -->
                    <meta property="dcterms:modified">{modifiedDate}</meta>
                    <dc:date>{modifiedDate}</dc:date>

                    <!-- Fixed-Layout Documents -->
                    <meta property="rendition:layout">pre-paginated</meta>
                    <meta property="rendition:spread">landscape</meta>
                    <meta name="fixed-layout" content="true" />
                    <meta name="orientation-lock" content="none" />
                    <meta name="primary-writing-mode" content="{writingMode}" />
                    <meta name="book-type" content="comic" />

                    <meta name="original-resolution" content="{origWidth}x{origHeight}" />
                    <meta name="SpineColor" content="#ffffff" />

                    <!-- etc. -->
                    <meta name="cover" content="cover" />
                    <dc:type>comic</dc:type>
                    </metadata>

                    <manifest>
                    <!-- navigation -->
                    <item media-type="application/xhtml+xml" id="toc" href="toc.xhtml" properties="nav" />
                    <item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml" />
                    <!-- style -->
                    <item media-type="text/css" id="style-fixed-layout-jp" href="styles/fixed.css"/>

                    <!-- image -->
                    {manifestImages}
                    <!-- xhtml -->
                    {manifestXhtmls}
                    </manifest>

                    <spine page-progression-direction="{direction}" toc="ncx">
                    {spineItems}
                    </spine>
                        <guide>
                            <reference type="cover" title="Cover" href="text/b_0000.xhtml" />
                        </guide>
                    </package>
                    """;
                WriteTextEntry(archive, "OEBPS/content.opf", contentOpf);
            }

            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
            throw;
        }
    }

    private static void WriteTextEntry(ZipArchive archive, string entryPath, string content)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}