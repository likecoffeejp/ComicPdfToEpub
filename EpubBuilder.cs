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
        bool isRtl)
    {
        if (pages == null || pages.Count == 0)
        {
            throw new ArgumentException("ePubに出力するページデータが空です。");
        }

        string tempPath = outputPath + ".tmp";
        string bookId = $"urn:uuid:{Guid.NewGuid()}";
        string escapedTitle = SecurityElement.Escape(title) ?? "Untitled";
        string escapedAuthor = SecurityElement.Escape(author) ?? string.Empty;
        string escapedPublisher = SecurityElement.Escape(publisher) ?? string.Empty;
        string direction = isRtl ? "rtl" : "ltr";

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

                // 3. OEBPS/style.css
                WriteTextEntry(archive, "OEBPS/style.css", """
                    @charset "UTF-8";
                    html, body {
                      margin: 0;
                      padding: 0;
                      width: 100%;
                      height: 100%;
                      background-color: #ffffff;
                      overflow: hidden;
                    }
                    svg, img {
                      display: block;
                      margin: 0;
                      padding: 0;
                      width: 100%;
                      height: 100%;
                    }
                    """);

                // 4. 画像と各ページのXHTMLを格納
                var manifestItems = new StringBuilder();
                var spineItems = new StringBuilder();
                var navItems = new StringBuilder();

                for (int i = 0; i < pages.Count; i++)
                {
                    var page = pages[i];
                    string xhtmlName = $"page_{page.PageNumber:D4}.xhtml";
                    string imgId = $"img_{page.PageNumber:D4}";
                    string pageId = $"p_{page.PageNumber:D4}";

                    var imgEntry = archive.CreateEntry($"OEBPS/images/{page.FileName}", CompressionLevel.NoCompression);
                    using (var imgStream = imgEntry.Open())
                    {
                        imgStream.Write(page.ImageBytes, 0, page.ImageBytes.Length);
                    }

                    // OEBPS/text/ 配下から OEBPS/images/ と OEBPS/style.css を参照するため ../ を付与
                    string xhtml = $"""
                        <?xml version="1.0" encoding="UTF-8"?>
                        <!DOCTYPE html>
                        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                        <head>
                          <meta charset="UTF-8"/>
                          <meta name="viewport" content="width={page.Width}, height={page.Height}"/>
                          <title>{escapedTitle} - {page.PageNumber}</title>
                          <link rel="stylesheet" type="text/css" href="../style.css"/>
                        </head>
                        <body>
                          <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"
                               version="1.1" width="100%" height="100%" viewBox="0 0 {page.Width} {page.Height}">
                            <image width="{page.Width}" height="{page.Height}" href="../images/{page.FileName}" xlink:href="../images/{page.FileName}"/>
                          </svg>
                        </body>
                        </html>
                        """;
                    WriteTextEntry(archive, $"OEBPS/text/{xhtmlName}", xhtml);

                    // 1ページ目(i == 0)に直接 cover-image プロパティを付与し、重複登録を防止
                    string imgProps = (i == 0) ? """ properties="cover-image" """.TrimEnd() : "";
                    manifestItems.AppendLine($"""    <item id="{imgId}" href="images/{page.FileName}" media-type="image/jpeg"{imgProps}/>""");
                    manifestItems.AppendLine($"""    <item id="{pageId}" href="text/{xhtmlName}" media-type="application/xhtml+xml" properties="svg"/>""");

                    string spreadProp;
                    if (i == 0)
                    {
                        spreadProp = isRtl ? "rendition:page-spread-left" : "rendition:page-spread-right";
                    }
                    else
                    {
                        bool isEvenIndex = (i % 2 == 1);
                        if (isRtl)
                            spreadProp = isEvenIndex ? "rendition:page-spread-right" : "rendition:page-spread-left";
                        else
                            spreadProp = isEvenIndex ? "rendition:page-spread-left" : "rendition:page-spread-right";
                    }

                    spineItems.AppendLine($"""    <itemref idref="{pageId}" properties="{spreadProp}"/>""");

                    if (i == 0)
                    {
                        navItems.AppendLine($"""      <li><a href="text/{xhtmlName}">表紙</a></li>""");
                    }
                }

                // 5. OEBPS/nav.xhtml
                string navXhtml = $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE html>
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                    <head>
                      <meta charset="UTF-8"/>
                      <title>目次</title>
                    </head>
                    <body>
                      <nav epub:type="toc" id="toc">
                        <h1>目次</h1>
                        <ol>
                    {navItems}    </ol>
                      </nav>
                    </body>
                    </html>
                    """;
                WriteTextEntry(archive, "OEBPS/nav.xhtml", navXhtml);

                // 6. OEBPS/content.opf（著者名・出版社名を反映）
                string authorTag = string.IsNullOrWhiteSpace(escapedAuthor)
                    ? string.Empty
                    : $"\n    <dc:creator>{escapedAuthor}</dc:creator>";
                string publisherTag = string.IsNullOrWhiteSpace(escapedPublisher)
                    ? string.Empty
                    : $"\n    <dc:publisher>{escapedPublisher}</dc:publisher>";

                string modifiedDate = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                string contentOpf = $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="BookId" prefix="rendition: http://www.idpf.org/vocab/rendition/#">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:identifier id="BookId">{bookId}</dc:identifier>
                        <dc:title>{escapedTitle}</dc:title>{authorTag}{publisherTag}
                        <dc:language>ja</dc:language>
                        <meta property="dcterms:modified">{modifiedDate}</meta>
                        <meta property="rendition:layout">pre-paginated</meta>
                        <meta property="rendition:orientation">auto</meta>
                        <meta property="rendition:spread">landscape</meta>
                      </metadata>
                      <manifest>
                        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                        <item id="css" href="style.css" media-type="text/css"/>
                    {manifestItems}  </manifest>
                      <spine page-progression-direction="{direction}">
                    {spineItems}  </spine>
                    </package>
                    """;
                WriteTextEntry(archive, "OEBPS/content.opf", contentOpf);
            }

            // 正常完了後に本番ファイルへ置き換え
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* クリーンアップ時の二次例外は無視 */ }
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