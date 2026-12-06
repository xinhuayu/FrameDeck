using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;

internal sealed class Deck : IDisposable
{
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Package = "http://schemas.openxmlformats.org/package/2006";
    private const string PptType = "application/vnd.openxmlformats-officedocument.presentationml.";
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
    private const string Namespaces = " xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\""
        + " xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\""
        + " xmlns:r=\"" + Office + "\"";
    private const string Relationships = "<Relationships xmlns=\"" + Package + "/relationships\">";
    private const string ShapeTree = "<p:spTree><p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/>"
        + "<p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>";
    private const string MasterColors = "<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr>";
    private const string Background = "<p:bg><p:bgPr><a:solidFill><a:srgbClr val=\"000000\"/>"
        + "</a:solidFill><a:effectLst/></p:bgPr></p:bg>";
    private const int LongSide = 12192000;
    private const int ShortSideMinimum = 914400;

    private readonly ZipArchive zip;
    private int count;
    private int width;
    private int height;
    public int SlideCount { get { return count; } }

    public Deck(Stream target)
    {
        zip = new ZipArchive(target, ZipArchiveMode.Create, true);
    }

    public void AddFrame(PngFrameReader frame, Stream input, CancellationToken cancellation)
    {
        int number = ++count;
        using (Stream image = zip.CreateEntry("ppt/media/frame" + number + ".png", CompressionLevel.NoCompression).Open())
            frame.CopyTo(input, image, cancellation);

        double aspect = frame.Aspect;
        if (number == 1)
        {
            width = aspect >= 1 ? LongSide : Math.Max(ShortSideMinimum, Rounded(LongSide * aspect));
            height = aspect <= 1 ? LongSide : Math.Max(ShortSideMinimum, Rounded(LongSide / aspect));
        }

        int pictureWidth = width;
        int pictureHeight = height;
        if (aspect > (double)width / height)
            pictureHeight = Rounded(width / aspect);
        else
            pictureWidth = Rounded(height * aspect);
        int x = (width - pictureWidth) / 2;
        int y = (height - pictureHeight) / 2;

        using (TextWriter slide = Xml("ppt/slides/slide" + number + ".xml"))
        {
            slide.Write("<p:sld" + Namespaces + "><p:cSld>" + Background + ShapeTree);
            slide.Write("<p:pic><p:nvPicPr><p:cNvPr id=\"2\" name=\"Frame {0}\"/>", number);
            slide.Write("<p:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></p:cNvPicPr><p:nvPr/></p:nvPicPr>");
            slide.Write("<p:blipFill><a:blip r:embed=\"rId2\" cstate=\"none\"/><a:stretch><a:fillRect/>"
                + "</a:stretch></p:blipFill><p:spPr><a:xfrm>");
            slide.Write("<a:off x=\"{0}\" y=\"{1}\"/><a:ext cx=\"{2}\" cy=\"{3}\"/>", x, y, pictureWidth, pictureHeight);
            slide.Write("</a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>"
                + "</p:spTree></p:cSld>" + MasterColors + "</p:sld>");
        }

        using (TextWriter rels = Xml("ppt/slides/_rels/slide" + number + ".xml.rels"))
        {
            rels.Write(Relationships);
            Relation(rels, "rId1", "slideLayout", "../slideLayouts/slideLayout1.xml");
            Relation(rels, "rId2", "image", "../media/frame" + number + ".png");
            rels.Write("</Relationships>");
        }
    }

    public void Finish(CancellationToken cancellation)
    {
        using (TextWriter types = Xml("[Content_Types].xml"))
        {
            types.Write("<Types xmlns=\"" + Package + "/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Default Extension=\"png\" ContentType=\"image/png\"/>");
            Override(types, "ppt/presentation.xml", PptType + "presentation.main+xml");
            Override(types, "ppt/presProps.xml", PptType + "presProps+xml");
            Override(types, "ppt/slideMasters/slideMaster1.xml", PptType + "slideMaster+xml");
            Override(types, "ppt/slideLayouts/slideLayout1.xml", PptType + "slideLayout+xml");
            Override(types, "ppt/theme/theme1.xml", "application/vnd.openxmlformats-officedocument.theme+xml");
            for (int i = 1; i <= count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                Override(types, "ppt/slides/slide" + i + ".xml", PptType + "slide+xml");
            }
            types.Write("</Types>");
        }

        using (TextWriter rels = Xml("_rels/.rels"))
        {
            rels.Write(Relationships);
            Relation(rels, "rId1", "officeDocument", "ppt/presentation.xml");
            rels.Write("</Relationships>");
        }

        using (TextWriter rels = Xml("ppt/_rels/presentation.xml.rels"))
        {
            rels.Write(Relationships);
            Relation(rels, "rId1", "slideMaster", "slideMasters/slideMaster1.xml");
            Relation(rels, "rId2", "presProps", "presProps.xml");
            for (int i = 1; i <= count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                Relation(rels, "rIdSlide" + i, "slide", "slides/slide" + i + ".xml");
            }
            rels.Write("</Relationships>");
        }

        using (TextWriter presentation = Xml("ppt/presentation.xml"))
        {
            presentation.Write("<p:presentation" + Namespaces + " autoCompressPictures=\"0\">"
                + "<p:sldMasterIdLst><p:sldMasterId id=\"2147483648\" r:id=\"rId1\"/></p:sldMasterIdLst><p:sldIdLst>");
            for (int i = 1; i <= count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                presentation.Write("<p:sldId id=\"{0}\" r:id=\"rIdSlide{1}\"/>", i + 255, i);
            }
            presentation.Write("</p:sldIdLst><p:sldSz cx=\"{0}\" cy=\"{1}\"/>", width, height);
            presentation.Write("<p:notesSz cx=\"6858000\" cy=\"9144000\"/></p:presentation>");
        }

        using (TextWriter properties = Xml("ppt/presProps.xml"))
        {
            // PowerPoint's High fidelity setting is represented by a DPI value of 32767.
            properties.Write("<p:presentationPr" + Namespaces + "><p:extLst>"
                + "<p:ext uri=\"{D31A062A-798A-4329-ABDD-BBA856620510}\">"
                + "<p14:defaultImageDpi xmlns:p14=\"http://schemas.microsoft.com/office/powerpoint/2010/main\" val=\"32767\"/>"
                + "</p:ext></p:extLst></p:presentationPr>");
        }

        using (TextWriter master = Xml("ppt/slideMasters/slideMaster1.xml"))
        {
            master.Write("<p:sldMaster" + Namespaces + "><p:cSld name=\"FrameDeck\">" + ShapeTree + "</p:spTree></p:cSld>"
                + "<p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\""
                + " accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>"
                + "<p:sldLayoutIdLst><p:sldLayoutId id=\"2147483649\" r:id=\"rId1\"/></p:sldLayoutIdLst></p:sldMaster>");
        }

        using (TextWriter rels = Xml("ppt/slideMasters/_rels/slideMaster1.xml.rels"))
        {
            rels.Write(Relationships);
            Relation(rels, "rId1", "slideLayout", "../slideLayouts/slideLayout1.xml");
            Relation(rels, "rId2", "theme", "../theme/theme1.xml");
            rels.Write("</Relationships>");
        }

        using (TextWriter layout = Xml("ppt/slideLayouts/slideLayout1.xml"))
            layout.Write("<p:sldLayout" + Namespaces + " type=\"blank\" preserve=\"1\"><p:cSld name=\"Blank\">"
                + ShapeTree + "</p:spTree></p:cSld>" + MasterColors + "</p:sldLayout>");

        using (TextWriter rels = Xml("ppt/slideLayouts/_rels/slideLayout1.xml.rels"))
        {
            rels.Write(Relationships);
            Relation(rels, "rId1", "slideMaster", "../slideMasters/slideMaster1.xml");
            rels.Write("</Relationships>");
        }

        using (Stream theme = Assembly.GetExecutingAssembly().GetManifestResourceStream("FrameDeck.Theme"))
        using (Stream target = zip.CreateEntry("ppt/theme/theme1.xml", CompressionLevel.Fastest).Open())
            theme.CopyTo(target);
    }

    private TextWriter Xml(string name)
    {
        var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
        writer.Write(Declaration);
        return writer;
    }

    private static void Relation(TextWriter writer, string id, string type, string target)
    {
        writer.Write("<Relationship Id=\"{0}\" Type=\"{1}/{2}\" Target=\"{3}\"/>", id, Office, type, target);
    }

    private static void Override(TextWriter writer, string part, string type)
    {
        writer.Write("<Override PartName=\"/{0}\" ContentType=\"{1}\"/>", part, type);
    }

    private static int Rounded(double value)
    {
        return Math.Max(1, (int)Math.Round(value));
    }

    public void Dispose()
    {
        zip.Dispose();
    }
}
