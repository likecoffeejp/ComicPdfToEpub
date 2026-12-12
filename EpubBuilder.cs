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
        bool isRtl = true,
        string titleKana = "",
        string authorKana = "",
        string seriesName = "",
        string seriesPosition = "")
    {
        if (pages.Count == 0)
            throw new ArgumentException("ページデータが空です。");

        if (File.Exists(outputPath))
            File.Delete(outputPath);

        string bookUuid = $"urn:uuid:{Guid.NewGuid()}";
        string modifiedDate = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        string direction = isRtl ? "rtl" : "ltr";

        using var fileStream = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Create);

        // 1. mimetype (無圧縮・ZIP先頭エントリ必須)
        var mimeEntry = archive.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var writer = new StreamWriter(mimeEntry.Open(), new UTF8Encoding(false)))
        {
            writer.Write("application/epub+zip");
        }

        // 2. META-INF/container.xml
        AddTextEntry(archive, "META-INF/container.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
              </rootfiles>
            </container>
            """);

        // 3. OEBPS/style.css
        AddTextEntry(archive, "OEBPS/style.css", """
            @charset "UTF-8";
            html, body {
              margin: 0;
              padding: 0;
              width: 100%;
              height: 100%;
              background-color: #000000;
              overflow: hidden;
            }
            svg {
              display: block;
              width: 100%;
              height: 100%;
            }
            """);

        // 4. 各ページの画像とXHTMLを追加
        var manifestItems = new StringBuilder();
        var spineItems = new StringBuilder();
        var navItems = new StringBuilder();

        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            string imgId = $"img_{page.PageNumber:D4}";
            string xhtmlId = $"page_{page.PageNumber:D4}";
            string imgRelPath = $"images/{page.FileName}";
            string xhtmlRelPath = $"xhtml/page_{page.PageNumber:D4}.xhtml";

            // JPEG画像は既に圧縮済みのため無圧縮格納
            var imgEntry = archive.CreateEntry($"OEBPS/{imgRelPath}", CompressionLevel.NoCompression);
            using (var imgStream = imgEntry.Open())
            {
                imgStream.Write(page.ImageBytes, 0, page.ImageBytes.Length);
            }

            string propertiesAttr = i == 0 ? " properties=\"cover-image\"" : "";
            manifestItems.AppendLine($"    <item id=\"{imgId}\" href=\"{imgRelPath}\" media-type=\"image/jpeg\"{propertiesAttr}/>");
            manifestItems.AppendLine($"    <item id=\"{xhtmlId}\" href=\"{xhtmlRelPath}\" media-type=\"application/xhtml+xml\" properties=\"svg\"/>");

            // 見開きページ配置指定（表紙は単独中央、以降は綴じ方向に応じて左右配置）
            string spreadProp = "";
            if (i == 0)
            {
                spreadProp = " properties=\"rendition:page-spread-center\"";
            }
            else if (isRtl)
            {
                spreadProp = (i % 2 == 1)
                    ? " properties=\"page-spread-right\""
                    : " properties=\"page-spread-left\"";
            }
            else
            {
                spreadProp = (i % 2 == 1)
                    ? " properties=\"page-spread-left\""
                    : " properties=\"page-spread-right\"";
            }

            spineItems.AppendLine($"    <itemref idref=\"{xhtmlId}\"{spreadProp}/>");

            if (i == 0)
            {
                navItems.AppendLine($"      <li><a href=\"{xhtmlRelPath}\">表紙</a></li>");
            }
            else if (i == 1)
            {
                navItems.AppendLine($"      <li><a href=\"{xhtmlRelPath}\">本編開始</a></li>");
            }

            string pageXhtml = $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE html>
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="ja">
                <head>
                  <meta charset="UTF-8"/>
                  <title>{EscapeXml(title)} - {page.PageNumber}</title>
                  <meta name="viewport" content="width={page.Width}, height={page.Height}"/>
                  <link rel="stylesheet" type="text/css" href="../style.css"/>
                </head>
                <body>
                  <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"
                       version="1.1" width="100%" height="100%" viewBox="0 0 {page.Width} {page.Height}">
                    <image width="{page.Width}" height="{page.Height}" xlink:href="../{imgRelPath}"/>
                  </svg>
                </body>
                </html>
                """;
            AddTextEntry(archive, $"OEBPS/{xhtmlRelPath}", pageXhtml);
        }

        // 5. OEBPS/nav.xhtml
        string navXhtml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="ja">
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
        AddTextEntry(archive, "OEBPS/nav.xhtml", navXhtml);

        // 6. OEBPS/content.opf
        var extraMeta = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(titleKana))
        {
            extraMeta.AppendLine($"    <meta refines=\"#pub-title\" property=\"file-as\">{EscapeXml(titleKana)}</meta>");
        }
        if (!string.IsNullOrWhiteSpace(author))
        {
            extraMeta.AppendLine($"    <dc:creator id=\"pub-creator\">{EscapeXml(author)}</dc:creator>");
            extraMeta.AppendLine("    <meta refines=\"#pub-creator\" property=\"role\" scheme=\"marc:relators\">aut</meta>");
            if (!string.IsNullOrWhiteSpace(authorKana))
            {
                extraMeta.AppendLine($"    <meta refines=\"#pub-creator\" property=\"file-as\">{EscapeXml(authorKana)}</meta>");
            }
        }
        if (!string.IsNullOrWhiteSpace(publisher))
        {
            extraMeta.AppendLine($"    <dc:publisher>{EscapeXml(publisher)}</dc:publisher>");
        }

        // シリーズ登録用メタデータ（ePub3標準 + Calibre/各種リーダー互換）
        if (!string.IsNullOrWhiteSpace(seriesName))
        {
            string escapedSeries = EscapeXml(seriesName);
            extraMeta.AppendLine($"    <meta property=\"belongs-to-collection\" id=\"pub-series\">{escapedSeries}</meta>");
            extraMeta.AppendLine("    <meta refines=\"#pub-series\" property=\"collection-type\">series</meta>");
            extraMeta.AppendLine($"    <meta name=\"calibre:series\" content=\"{escapedSeries}\"/>");

            if (!string.IsNullOrWhiteSpace(seriesPosition))
            {
                string escapedPos = EscapeXml(seriesPosition);
                extraMeta.AppendLine($"    <meta refines=\"#pub-series\" property=\"group-position\">{escapedPos}</meta>");
                extraMeta.AppendLine($"    <meta name=\"calibre:series_index\" content=\"{escapedPos}\"/>");
            }
        }

        string coverImgId = $"img_{pages[0].PageNumber:D4}";

        string contentOpf = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/opf" version="3.0" unique-identifier="pub-id" xml:lang="ja"
                     prefix="rendition: http://www.idpf.org/vocab/rendition/#">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="pub-id">{bookUuid}</dc:identifier>
                <dc:title id="pub-title">{EscapeXml(title)}</dc:title>
                <meta refines="#pub-title" property="title-type">main</meta>
                <dc:language>ja</dc:language>
                <meta property="dcterms:modified">{modifiedDate}</meta>
            {extraMeta}    <meta name="cover" content="{coverImgId}"/>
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
        AddTextEntry(archive, "OEBPS/content.opf", contentOpf);
    }

    private static void AddTextEntry(ZipArchive archive, string entryPath, string content)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content.TrimStart());
    }

    private static string EscapeXml(string text)
    {
        return SecurityElement.Escape(text) ?? string.Empty;
    }
}