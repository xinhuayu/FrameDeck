using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

internal struct PixelSize
{
    public readonly uint Width;
    public readonly uint Height;

    public PixelSize(uint width, uint height)
    {
        Width = width;
        Height = height;
    }

    public bool Matches(PixelSize other)
    {
        return Width == other.Width && Height == other.Height;
    }

    public override string ToString()
    {
        return string.Format("{0} × {1}", Width, Height);
    }
}

internal sealed class SourceFrameRange
{
    public int SourceStart;
    public int Start;
    public int End;
    public PixelSize Size;
    public string Format;
}

internal sealed class ResolutionReport
{
    public readonly int VerifiedFrames;
    public readonly PixelSize? UniformSize;

    public ResolutionReport(int verifiedFrames, PixelSize? uniformSize)
    {
        VerifiedFrames = verifiedFrames;
        UniformSize = uniformSize;
    }
}

internal sealed class ResolutionVerificationException : IOException
{
    public ResolutionVerificationException(string message) : base(message) { }
}

internal static class ResolutionVerifier
{
    private static readonly XNamespace Presentation = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static ResolutionReport Verify(IList<string> parts, IList<SourceFrameRange> source, CancellationToken cancellation,
        Action<int, string, int, PixelSize, PixelSize> recordFrame = null, Action<int, ZipArchiveEntry> savePicture = null)
    {
        int expected = source[source.Count - 1].End + 1;
        int index = 0;
        int range = 0;
        var png = new PngFrameReader();
        foreach (string path in parts)
        {
            cancellation.ThrowIfCancellationRequested();
            string part = Path.GetFileName(path);
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    int localIndex = 0;
                    var presentation = ReadXml(zip, "ppt/presentation.xml");
                    var relationships = ReadRelationships(zip, "ppt/_rels/presentation.xml.rels");
                    foreach (XElement slideId in presentation.Elements(Presentation + "sldIdLst").Elements(Presentation + "sldId"))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int slide = ++localIndex;
                        if (index >= expected)
                            throw new InvalidDataException("The export has more slides than decoded source frames.");
                        string number = slide.ToString(CultureInfo.InvariantCulture);
                        string slideFile = "slide" + number + ".xml";
                        RequireRelationship(relationships, (string)slideId.Attribute(OfficeRelationships + "id"),
                            "slide", "slides/" + slideFile);

                        XElement slideXml = ReadXml(zip, "ppt/slides/" + slideFile);
                        XElement[] images = slideXml.Elements(Presentation + "cSld").Elements(Presentation + "spTree")
                            .Elements(Presentation + "pic").Elements(Presentation + "blipFill").Elements(Drawing + "blip")
                            .Take(2).ToArray();
                        if (images.Length != 1)
                            throw new InvalidDataException("Slide " + number + " does not reference exactly one PNG.");

                        string image = "frame" + number + ".png";
                        var slideRelationships = ReadRelationships(zip, "ppt/slides/_rels/" + slideFile + ".rels");
                        RequireRelationship(slideRelationships, (string)images[0].Attribute(OfficeRelationships + "embed"),
                            "image", "../media/" + image);

                        PixelSize actual;
                        ZipArchiveEntry embeddedImage = FindEntry(zip, "ppt/media/" + image);
                        using (Stream stream = embeddedImage.Open())
                            actual = png.ReadDimensions(stream, cancellation);
                        PixelSize original = source[range].Size;
                        if (!actual.Matches(original))
                        {
                            throw new ResolutionVerificationException(string.Format(
                                "Frame {0:N0} in {1}, slide {2:N0}, is {3} pixels. The source frame is {4} pixels.",
                                index + 1, part, slide, actual, original));
                        }
                        if (recordFrame != null)
                            recordFrame(index + 1, part, slide, original, actual);
                        if (savePicture != null)
                            savePicture(index + 1, embeddedImage);

                        if (index == source[range].End)
                            range++;
                        index++;
                    }
                    if (localIndex == 0)
                        throw new InvalidDataException("This deck contains no slides.");
                }
            }
            catch (ResolutionVerificationException)
            {
                throw;
            }
            catch (InvalidDataException error)
            {
                throw new ResolutionVerificationException(part + ": " + error.Message);
            }
            catch (XmlException error)
            {
                throw new ResolutionVerificationException(part + ": " + error.Message);
            }
            catch (IOException error)
            {
                throw new ResolutionVerificationException(part + ": " + error.Message);
            }
        }

        if (index != expected)
            throw new ResolutionVerificationException(string.Format(
                "The export contains {0:N0} slides for {1:N0} decoded source frames.", index, expected));

        PixelSize first = source[0].Size;
        PixelSize? uniformSize = source.All(span => span.Size.Matches(first)) ? (PixelSize?)first : null;
        return new ResolutionReport(index, uniformSize);
    }

    private static XElement ReadXml(ZipArchive zip, string name)
    {
        using (Stream stream = FindEntry(zip, name).Open())
        using (XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            return XElement.Load(reader);
    }

    private static ZipArchiveEntry FindEntry(ZipArchive zip, string name)
    {
        ZipArchiveEntry entry = zip.GetEntry(name);
        if (entry == null)
            throw new InvalidDataException("The PowerPoint package is missing " + name + ".");
        return entry;
    }

    private static Dictionary<string, XElement> ReadRelationships(ZipArchive zip, string path)
    {
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement relationship in ReadXml(zip, path).Elements(PackageRelationships + "Relationship"))
        {
            string id = (string)relationship.Attribute("Id");
            if (string.IsNullOrEmpty(id) || byId.ContainsKey(id))
                throw new InvalidDataException("The PowerPoint package contains an invalid relationship ID.");
            byId.Add(id, relationship);
        }
        return byId;
    }

    private static void RequireRelationship(Dictionary<string, XElement> relationships, string id, string type, string target)
    {
        XElement item;
        if (id == null || !relationships.TryGetValue(id, out item) || (string)item.Attribute("Target") != target
            || (string)item.Attribute("Type") != OfficeRelationships.NamespaceName + "/" + type
            || (string)item.Attribute("TargetMode") == "External")
            throw new InvalidDataException("The PowerPoint package contains an invalid link to " + target + ".");
    }
}
