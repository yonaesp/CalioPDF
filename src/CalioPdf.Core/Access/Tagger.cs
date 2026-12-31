using CalioPdf.Core.Conversion;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Access;

public sealed record TagOutcome(byte[] Document, int Headings, int Paragraphs, int Lists, int Tables, int Figures, int Links, int Fields);

/// <summary>Etiqueta un PDF: dice qué es cada cosa (título, párrafo, lista, tabla, imagen, enlace) y en qué orden se lee, que es lo que necesita un lector de pantalla.
/// La página se pinta exactamente igual: solo se rodean sus órdenes con marcas.</summary>
public static class Tagger
{
    private sealed class Node(string type)
    {
        public string Type { get; set; } = type;
        public Node? Parent { get; private set; }
        /// <summary>Otra etiqueta, un trozo de página (Marca) o un objeto (Pieza).</summary>
        public List<object> Kids { get; } = [];
        public PdfDictionary? Attributes { get; set; }
        public string? Alt { get; set; }
        public PdfIndirectReference? Reference { get; set; }
        public Node Add(Node child, int at = -1) { child.Parent = this; if (at < 0) Kids.Add(child); else Kids.Insert(at, child); return child; }
        public bool Used => Kids.Any(k => k is not Node n || n.Used);
    }
    private sealed record Mark(int Page, int Id);
    private sealed record Piece(int Page, PdfIndirectReference Object);
    private sealed record Leaf(PdfContentBounds Box, Node? Node, bool Image = false);
    private static readonly Node Artifact = new("Artifact");

    public static bool IsTagged(PdfDocument document) => Get(document, document.Trailer, "Root") is PdfDictionary root
        && Get(document, root, "StructTreeRoot") is PdfDictionary tree && Get(document, tree, "K") is not (null or PdfArray { Count: 0 });

    public static TagOutcome Tag(byte[] source, string language, CancellationToken cancel = default, Action<string>? progress = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        using PdfiumDocument render = PdfiumDocument.Open(source);
        IReadOnlyList<PageNode> pages = Pages(document);
        progress?.Invoke(T("Entendiendo las páginas"));
        var flow = new FlowPage[pages.Count];
        for (int p = 0; p < pages.Count; p++) { cancel.ThrowIfCancellationRequested(); flow[p] = PageLayout.Read(document, render, p, cancel); }
        var styles = new FlowStyles(flow);
        HashSet<string> repeated = FlowStyles.Repeated(flow);

        var root = new Node("Document");
        var update = new PdfIncrementalUpdateBuilder(document);
        var changed = new Dictionary<int, PdfDictionary>();
        var parents = new SortedDictionary<int, object>(); // número → etiquetas de una página, por marca; o la etiqueta de un objeto
        int key = pages.Count, level = 0;
        for (int p = 0; p < pages.Count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(T($"Etiquetando: página {p + 1} de {pages.Count}"));
            var leaves = new List<Leaf>();
            var tops = new List<(Node Node, PdfContentBounds Box)>();
            Node? list = null;
            foreach (FlowItem item in flow[p].Items)
            {
                if (FlowStyles.IsEdge(item, flow[p]) && repeated.Contains(FlowStyles.Key(item))) { foreach (PdfContentBounds b in Boxes(item)) leaves.Add(new Leaf(b, null)); continue; }
                if (item is not FlowText { Mark: not null }) list = null;
                foreach (Node made in Build(item, styles, leaves, ref list, ref level)) { root.Add(made); tops.Add((made, item.Box)); }
            }
            PageGeometry g = render.GetGeometry(p);
            var annotations = Annotations(document, pages[p], update, changed, out bool rebuilt);
            var links = new List<(PdfContentBounds Box, PdfIndirectReference Reference)>();
            foreach (var (reference, dictionary) in annotations)
                if (Subtype(document, dictionary) == "Link" && Box(document, dictionary, g) is { } box) links.Add((box, reference));
            var owned = new List<Node>();
            var inside = new Dictionary<PdfIndirectReference, Node>();
            byte[] content = Write(document, source, render, p, g, leaves, links, root, owned, inside);
            parents[p] = owned;

            foreach (var (reference, original) in annotations)
            {
                cancel.ThrowIfCancellationRequested();
                string type = Subtype(document, original);
                PdfDictionary annotation = changed.GetValueOrDefault(reference.ObjectNumber, original);
                if (type is "Popup" or "" or "PrinterMark") continue;
                PdfContentBounds? box = Box(document, annotation, g);
                Node node;
                if (type == "Link")
                {
                    if (!inside.TryGetValue(reference, out Node? link)) link = Place(new Node("Link"), box);
                    node = link;
                    if (string.IsNullOrWhiteSpace(ReadText(Get(document, annotation, "Contents")))) annotation = With(annotation, ("Contents", Text(Target(document, annotation))));
                }
                else if (type == "Widget")
                {
                    node = Place(new Node("Form"), box);
                    Describe(document, reference, ref annotation, changed);
                }
                else
                {
                    node = Place(new Node("Annot"), box);
                    if (string.IsNullOrWhiteSpace(ReadText(Get(document, annotation, "Contents")))) annotation = With(annotation, ("Contents", Text("Comentario")));
                }
                node.Kids.Add(new Piece(p, reference));
                parents[key] = node;
                changed[reference.ObjectNumber] = With(annotation, ("StructParent", new PdfInteger(key++)));
            }

            Node Place(Node node, PdfContentBounds? box)
            {
                if (box is not { } at) return root.Add(node);
                double x = (at.Left + at.Right) / 2, y = (at.Bottom + at.Top) / 2;
                // Dentro de una celda, en la celda; si no, detrás de lo último que queda por encima.
                if (leaves.Where(l => l.Node is not null && !l.Image && Contains(l.Box, x, y, 0) && Cell(l.Node) is not null).OrderBy(l => l.Box.Width * l.Box.Height).FirstOrDefault() is { } leaf) return Cell(leaf.Node!)!.Add(node);
                int after = tops.FindLastIndex(t => t.Box.Bottom + 2 >= y || Contains(t.Box, x, y, 1));
                int index = after < 0 ? tops.Count == 0 ? root.Kids.Count : root.Kids.IndexOf(tops[0].Node) : root.Kids.IndexOf(tops[after].Node) + 1;
                tops.Insert(after + 1, (node, at));
                return root.Add(node, index);
            }
            static Node? Cell(Node n) { for (Node? at = n; at is not null; at = at.Parent) if (at.Type is "TD" or "TH") return at; return null; }

            PdfIndirectReference stream = update.AddObject(Deflate(content));
            PdfDictionary page = With(changed.GetValueOrDefault(pages[p].Reference.ObjectNumber, pages[p].Dictionary), ("Contents", stream), ("StructParents", new PdfInteger(p)), ("Tabs", N("S")));
            if (rebuilt) page = With(page, ("Annots", new PdfArray(annotations.Select(a => (PdfObject)a.Reference))));
            changed[pages[p].Reference.ObjectNumber] = page;
        }

        progress?.Invoke(T("Escribiendo las etiquetas"));
        PdfIndirectReference tree = update.ReserveObject();
        int[] counts = new int[7];
        Save(root, tree);
        var numbers = new List<PdfObject>();
        foreach (var (number, value) in parents)
        {
            numbers.Add(new PdfInteger(number));
            numbers.Add(value is List<Node> nodes ? new PdfArray(nodes.Select(n => (PdfObject)n.Reference!)) : ((Node)value).Reference!);
        }
        PdfIndirectReference map = update.AddObject(Dict(("Nums", new PdfArray(numbers))));
        update.SetObject(tree, Dict(("Type", N("StructTreeRoot")), ("K", new PdfArray([root.Reference!])), ("ParentTree", map), ("ParentTreeNextKey", new PdfInteger(key))));
        var catalogue = (PdfIndirectReference)document.Trailer[N("Root")];
        PdfDictionary rootDictionary = changed.GetValueOrDefault(catalogue.ObjectNumber, (PdfDictionary)Resolve(document, catalogue));
        changed[catalogue.ObjectNumber] = With(rootDictionary, ("StructTreeRoot", tree), ("MarkInfo", Dict(("Marked", new PdfBoolean(true)))), ("Lang", new PdfString(System.Text.Encoding.ASCII.GetBytes(language), PdfStringForm.Literal)));
        foreach (var (number, dictionary) in changed)
            if (document.CrossReferences.ContainsKey(number)) update.ReplaceObject(number, dictionary); else update.SetObject(new PdfIndirectReference(number, 0), dictionary);
        return new TagOutcome(update.Build(), counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], counts[6]);

        void Save(Node node, PdfIndirectReference parent)
        {
            node.Reference = update.ReserveObject();
            int kind = node.Type switch { ['H', >= '1' and <= '6'] => 0, "P" => 1, "L" => 2, "Table" => 3, "Figure" => 4, "Link" => 5, "Form" => 6, _ => -1 };
            if (kind >= 0) counts[kind]++;
            int home = Home(node);
            var kids = new List<PdfObject>();
            foreach (object kid in node.Kids)
                switch (kid)
                {
                    case Node n when n.Used || n.Type is "TD" or "TH" && node.Used: Save(n, node.Reference); kids.Add(n.Reference!); break;
                    case Mark m: kids.Add(m.Page == home ? new PdfInteger(m.Id) : Dict(("Type", N("MCR")), ("Pg", pages[m.Page].Reference), ("MCID", new PdfInteger(m.Id)))); break;
                    case Piece o: kids.Add(Dict(("Type", N("OBJR")), ("Obj", o.Object), ("Pg", pages[o.Page].Reference))); break;
                }
            var entries = new List<(string, PdfObject)> { ("Type", N("StructElem")), ("S", N(node.Type)), ("P", parent), ("K", kids.Count == 1 ? kids[0] : new PdfArray(kids)) };
            if (home >= 0) entries.Add(("Pg", pages[home].Reference));
            if (node.Attributes is { } a) entries.Add(("A", a));
            if (node.Alt is { } alt) entries.Add(("Alt", Text(alt)));
            update.SetObject(node.Reference, Dict([.. entries]));
        }
        static int Home(Node n) => n.Kids.Select(k => k switch { Mark m => m.Page, Piece o => o.Page, _ => -1 }).FirstOrDefault(p => p >= 0, -1);
    }

    // ───────────────────────── Qué es cada cosa ─────────────────────────

    private static IEnumerable<PdfContentBounds> Boxes(FlowItem item) => item switch
    {
        FlowLine l => l.Parts.Select(p => p.Box),
        FlowTable t => t.Cells.SelectMany(c => c.Items).SelectMany(Boxes),
        _ => [item.Box]
    };

    private static List<Node> Build(FlowItem item, FlowStyles styles, List<Leaf> leaves, ref Node? list, ref int level)
    {
        switch (item)
        {
            case FlowText { Mark: not null } t:
            {
                bool fresh = list is null;
                list ??= new Node("L") { Attributes = Dict(("O", N("List")), ("ListNumbering", N(t.Bullet ? "Disc" : "Decimal"))) };
                leaves.Add(new Leaf(t.Box, list.Add(new Node("LI")).Add(new Node("LBody"))));
                return fresh ? [list] : [];
            }
            case FlowText t:
            {
                int wanted = styles.Level(t);
                // Un título no puede saltarse niveles: detrás de uno de primero va, como mucho, uno de segundo.
                if (wanted > 0) level = wanted = Math.Min(wanted, level + 1);
                var node = new Node(wanted > 0 ? $"H{wanted}" : "P");
                leaves.Add(new Leaf(t.Box, node));
                return [node];
            }
            case FlowLine l:
            {
                var node = new Node("P");
                foreach (FlowText part in l.Parts) leaves.Add(new Leaf(part.Box, node));
                return [node];
            }
            case FlowImage m:
            {
                var node = Figure(m.Box);
                leaves.Add(new Leaf(m.Box, node, true));
                return [node];
            }
            case FlowTable t when t.Cells.Count == 1 || t.Rows.Count <= 2 && t.Columns.Count <= 2:
            {
                // Un recuadro con texto dentro no es una tabla.
                var nodes = new List<Node>();
                Node? own = null;
                foreach (FlowItem inner in t.Cells.SelectMany(c => c.Items)) nodes.AddRange(Build(inner, styles, leaves, ref own, ref level));
                return nodes;
            }
            case FlowTable t:
            {
                var table = new Node("Table");
                bool heading = t.Rows.Count > 2 && Heads(t);
                foreach (var row in t.Cells.GroupBy(c => c.Row).OrderBy(r => r.Key))
                {
                    Node line = table.Add(new Node("TR"));
                    foreach (FlowCell c in row.OrderBy(c => c.Column))
                    {
                        bool head = heading && c.Row == 0;
                        var facts = new List<(string, PdfObject)> { ("O", N("Table")) };
                        if (head) facts.Add(("Scope", N("Column")));
                        if (c.RowSpan > 1) facts.Add(("RowSpan", new PdfInteger(c.RowSpan)));
                        if (c.ColumnSpan > 1) facts.Add(("ColSpan", new PdfInteger(c.ColumnSpan)));
                        Node cell = line.Add(new Node(head ? "TH" : "TD") { Attributes = facts.Count > 1 ? Dict([.. facts]) : null });
                        Node? own = null;
                        int none = 0;
                        foreach (FlowItem inner in c.Items)
                            foreach (Node n in Build(inner, styles, leaves, ref own, ref none)) { if (n.Type[0] == 'H') n.Type = "P"; cell.Add(n); }
                    }
                }
                return [table];
            }
            default: return [];
        }
    }

    /// <summary>¿La primera fila es la cabecera? Lo es si se distingue de la siguiente por el fondo o la negrita.</summary>
    private static bool Heads(FlowTable t)
    {
        static bool Bold(FlowCell c) => FlowStyles.Texts(c.Items).SelectMany(x => x.Runs).ToArray() is { Length: > 0 } runs && runs.All(r => r.Bold);
        FlowCell[] first = [.. t.Cells.Where(c => c.Row == 0 && c.Items.Count > 0)], second = [.. t.Cells.Where(c => c.Row == 1 && c.Items.Count > 0)];
        if (first.Length < 2) return false;
        return first.All(Bold) && !second.All(Bold) || first.All(c => c.Fill is not null) && !second.All(c => c.Fill == first[0].Fill);
    }

    private static Node Figure(PdfContentBounds b) => new("Figure") { Attributes = Dict(("O", N("Layout")), ("Placement", N("Block")), ("BBox", Numbers(b.Left, b.Bottom, b.Right, b.Top))) };

    // ───────────────────────── Las marcas ─────────────────────────

    private static bool Contains(PdfContentBounds b, double x, double y, double near) => x >= b.Left - near && x <= b.Right + near && y >= b.Bottom - near && y <= b.Top + near;

    private static byte[] Write(PdfDocument document, byte[] source, PdfiumDocument render, int page, PageGeometry g, List<Leaf> leaves, List<(PdfContentBounds Box, PdfIndirectReference Reference)> links,
        Node root, List<Node> owned, Dictionary<PdfIndirectReference, Node> inside)
    {
        List<PdfContentInstruction> content = Unmark(document, page, PageSurgeon.Normalize(new PdfPageContentReader(document).ReadInstructions(page), 1000));
        IReadOnlyList<PdfiumObject> objects;
        using (PdfiumDocument normal = PdfiumDocument.Open(SetPageContent(document, page, PdfContentStreamWriter.Write(content)))) objects = normal.GetObjects(page);
        PdfContentBounds Local(PdfiumObject o) => new(o.Left - g.CropLeft, o.Bottom - g.CropBottom, o.Right - g.CropLeft, o.Top - g.CropBottom);

        // Texto: cada orden, a la pieza que la contiene.
        PdfiumObject[] texts = [.. objects.Where(o => o.Type == 1)];
        int shows = content.Count(i => i.Operator is "Tj" or "'" or "\"" or "TJ" && PageSurgeon.ShowsText(i));
        var words = new Node?[shows];
        Node? loose = null, last = null;
        Node Loose() => loose ??= root.Add(new Node("P"));
        for (int i = 0; i < shows; i++)
        {
            if (texts.Length != shows) { words[i] = Loose(); continue; }
            PdfContentBounds b = Local(texts[i]);
            double x = (b.Left + b.Right) / 2, y = (b.Bottom + b.Top) / 2;
            if (y < 0 || y > g.Height || x < 0 || x > g.Width) { words[i] = Artifact; continue; }
            Leaf? leaf = leaves.Where(l => !l.Image && Contains(l.Box, x, y, 1.5)).OrderBy(l => l.Box.Width * l.Box.Height).FirstOrDefault();
            // Un espacio suelto no cae en ninguna pieza: va con lo anterior.
            if (leaf is null && b.Width * b.Height < 1 && last is not null) { words[i] = last; continue; }
            leaf ??= leaves.Where(l => !l.Image).Select(l => (Leaf: l, Far: Math.Max(0, Math.Max(l.Box.Left - x, x - l.Box.Right)) + 2 * Math.Max(0, Math.Max(l.Box.Bottom - y, y - l.Box.Top)))).Where(l => l.Far < 12).OrderBy(l => l.Far).FirstOrDefault().Leaf;
            Node node = leaf is null ? Loose() : leaf.Node ?? Artifact;
            if (node != Artifact && links.FirstOrDefault(l => Contains(l.Box, x, y, 0)) is { Reference: { } link })
            {
                if (!inside.TryGetValue(link, out Node? wrap)) inside[link] = wrap = node.Add(new Node("Link"));
                node = wrap;
            }
            words[i] = last = node;
        }
        var filled = words.Where(w => w is not null).ToHashSet();

        // Imágenes y grupos de dibujo.
        PdfDictionary? named = Get(document, Pages(document)[page].Resources, "XObject") as PdfDictionary;
        int Kind(PdfContentInstruction ins) => ins.Operator == "BI" ? 3 : ins.Operator == "Do" && ins.Operands is [PdfName name] && named is not null && Get(document, named, name.ValueAsLatin1()) is PdfStream x
            && Get(document, x.Dictionary, "Subtype") is PdfName s ? s.ValueAsLatin1() == "Form" ? 5 : 3 : 0;
        int[] draws = [.. content.Select(Kind).Where(k => k > 0)];
        PdfiumObject[] pictures = [.. objects.Where(o => o.Type is 3 or 5)];
        bool known = draws.Length == pictures.Length && !draws.Where((d, i) => d != pictures[i].Type).Any();
        var images = new Node?[draws.Length];
        bool text = shows > 0 || leaves.Any(l => !l.Image && l.Node is not null);
        for (int i = 0; i < draws.Length; i++)
        {
            images[i] = Artifact;
            if (!known) continue;
            PdfContentBounds b = Local(pictures[i]);
            double cover = Math.Max(0, Math.Min(b.Right, g.Width) - Math.Max(0, b.Left)) * Math.Max(0, Math.Min(b.Top, g.Height) - Math.Max(0, b.Bottom)) / (g.Width * g.Height);
            if (draws[i] == 5 && leaves.Where(l => l is { Node: not null, Image: false } && !filled.Contains(l.Node) && Contains(b, (l.Box.Left + l.Box.Right) / 2, (l.Box.Bottom + l.Box.Top) / 2, 1)).ToArray() is { Length: > 0 } written)
            {
                images[i] = written[0].Node;
                foreach (Leaf l in written) filled.Add(l.Node!);
                continue;
            }
            if (cover <= 0 || b.Width < 18 || b.Height < 18 || cover > 0.85 && text) continue;
            // Un grupo con texto encima es un fondo o un marco.
            if (draws[i] == 5 && texts.Any(t => Contains(b, (t.Left + t.Right) / 2 - g.CropLeft, (t.Bottom + t.Top) / 2 - g.CropBottom, 0))) continue;
            Leaf? leaf = leaves.FirstOrDefault(l => l.Image && l.Node is not null && Contains(l.Box, (b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2, 2));
            images[i] = leaf?.Node ?? (leaves.Any(l => l.Node is null && Contains(l.Box, (b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2, 2)) ? Artifact : root.Add(Figure(b)));
        }

        // Se escribe.
        var output = new List<PdfContentInstruction>(content.Count + 200);
        Node? open = null;
        void Switch(Node? to)
        {
            if (ReferenceEquals(open, to)) return;
            if (open is not null) output.Add(new PdfContentInstruction("EMC", 0, []));
            open = to;
            if (to is null) return;
            if (to == Artifact) { output.Add(new PdfContentInstruction("BMC", 0, [N("Artifact")])); return; }
            output.Add(new PdfContentInstruction("BDC", 0, [N(to.Type), Dict(("MCID", new PdfInteger(owned.Count)))]));
            to.Kids.Add(new Mark(page, owned.Count));
            owned.Add(to);
        }
        int show = 0, draw = 0;
        var path = new List<PdfContentInstruction>();
        var spans = new Stack<bool>(); // las marcas que ya traía: si llevan el texto de verdad (ActualText), lo de dentro no se parte
        for (int i = 0; i < content.Count; i++)
        {
            PdfContentInstruction ins = content[i];
            bool locked = spans.Contains(true);
            switch (ins.Operator)
            {
                case "m" or "re" or "l" or "c" or "v" or "y" or "h" or "W" or "W*": path.Add(ins); continue;
                case "n": output.AddRange(path); path.Clear(); output.Add(ins); continue;
                case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*":
                    if (!locked) Switch(Artifact);
                    output.AddRange(path); path.Clear(); output.Add(ins);
                    continue;
                case "sh": if (!locked) Switch(Artifact); break;
                case "BT" or "ET": if (!locked) Switch(null); break;
                case "BDC" or "BMC":
                {
                    bool real = ins.Operands is [PdfName { } tag, ..] && tag.ValueAsLatin1() != "OC";
                    if (!locked) Switch(real && Next(i) is { } inner ? inner : null);
                    spans.Push(real);
                    break;
                }
                case "EMC": if (spans.Count > 0) { if (!spans.Pop() && !locked) Switch(null); } else continue; break;
                case "Tj" or "TJ" or "'" or "\"":
                    if (!PageSurgeon.ShowsText(ins)) break;
                    if (!locked) Switch(words[show]);
                    show++;
                    break;
                case "Do" or "BI":
                    if (Kind(ins) == 0) break;
                    if (!locked) Switch(images[draw]);
                    draw++;
                    break;
            }
            output.Add(ins);
        }
        Switch(null);
        output.AddRange(path);
        return PdfContentStreamWriter.Write(output);

        // Lo primero que se escribe dentro de una marca que ya venía.
        Node? Next(int from)
        {
            int depth = 0;
            for (int i = from; i < content.Count; i++)
            {
                if (content[i].Operator is "BDC" or "BMC") depth++;
                else if (content[i].Operator == "EMC" && --depth == 0) return null;
                else if (content[i].Operator is "Tj" or "TJ" or "'" or "\"" && PageSurgeon.ShowsText(content[i])) return words[show];
            }
            return null;
        }
    }

    /// <summary>Quita las marcas de unas etiquetas anteriores. Se quedan las capas y las que llevan el texto de verdad de unas letras (ActualText).</summary>
    private static List<PdfContentInstruction> Unmark(PdfDocument document, int page, List<PdfContentInstruction> content)
    {
        PdfDictionary? named = Get(document, Pages(document)[page].Resources, "Properties") as PdfDictionary;
        var result = new List<PdfContentInstruction>(content.Count);
        var kept = new Stack<bool>();
        foreach (PdfContentInstruction ins in content)
        {
            if (ins.Operator is "BMC" or "BDC")
            {
                PdfDictionary? facts = ins.Operands.Count < 2 ? null : ins.Operands[1] is PdfName name ? named is null ? null : Get(document, named, name.ValueAsLatin1()) as PdfDictionary : ins.Operands[1] as PdfDictionary;
                bool layer = ins.Operands is [PdfName tag, ..] && tag.ValueAsLatin1() == "OC", actual = facts is not null && Get(document, facts, "ActualText") is not null;
                kept.Push(layer || actual);
                if (layer) result.Add(ins);
                else if (actual) result.Add(new PdfContentInstruction("BDC", 0, [N("Span"), Dict(("ActualText", Get(document, facts!, "ActualText")!))]));
                continue;
            }
            if (ins.Operator == "EMC" && (kept.Count == 0 || !kept.Pop())) continue;
            result.Add(ins);
        }
        return result;
    }

    // ───────────────────────── Enlaces y campos ─────────────────────────

    private static List<(PdfIndirectReference Reference, PdfDictionary Dictionary)> Annotations(PdfDocument document, PageNode page, PdfIncrementalUpdateBuilder update, Dictionary<int, PdfDictionary> changed, out bool rebuilt)
    {
        rebuilt = false;
        var found = new List<(PdfIndirectReference, PdfDictionary)>();
        if (Get(document, page.Dictionary, "Annots") is not PdfArray array) return found;
        var seen = new HashSet<int>();
        foreach (PdfObject entry in array)
        {
            // La misma dos veces en la lista es una sola.
            if (entry is PdfIndirectReference twice && !seen.Add(twice.ObjectNumber)) { rebuilt = true; continue; }
            if (Resolve(document, entry) is not PdfDictionary dictionary) { rebuilt = true; continue; }
            if (entry is PdfIndirectReference reference) found.Add((reference, dictionary));
            else
            {
                // Escrita en la propia lista: pasa a ser un objeto, que es lo que pide el árbol de etiquetas. Se escribe al final, con las demás.
                PdfIndirectReference made = update.ReserveObject();
                changed[made.ObjectNumber] = dictionary;
                found.Add((made, dictionary));
                rebuilt = true;
            }
        }
        return found;
    }

    private static string Subtype(PdfDocument document, PdfDictionary annotation) => Get(document, annotation, "Subtype") is PdfName s ? s.ValueAsLatin1() : "";

    private static PdfContentBounds? Box(PdfDocument document, PdfDictionary annotation, PageGeometry g) => NumberArray(document, Get(document, annotation, "Rect")) is [var a, var b, var c, var d]
        ? new PdfContentBounds(Math.Min(a, c) - g.CropLeft, Math.Min(b, d) - g.CropBottom, Math.Max(a, c) - g.CropLeft, Math.Max(b, d) - g.CropBottom) : null;

    private static string Target(PdfDocument document, PdfDictionary link) =>
        Get(document, link, "A") is PdfDictionary action && Get(document, action, "URI") is PdfString uri ? T($"Enlace a {ReadText(uri)}") : T("Enlace a otra parte del documento");

    /// <summary>Un campo sin descripción toma su nombre, que es lo que leerá en voz alta el lector de pantalla.</summary>
    private static void Describe(PdfDocument document, PdfIndirectReference reference, ref PdfDictionary widget, Dictionary<int, PdfDictionary> changed)
    {
        PdfDictionary at = widget;
        PdfIndirectReference where = reference;
        for (int depth = 0; depth < 32; depth++)
        {
            if (Get(document, at, "TU") is not null) return;
            if (ReadText(Get(document, at, "T")) is { Length: > 0 } name)
            {
                PdfDictionary named = With(at, ("TU", Text(name.Replace('_', ' ').Trim())));
                if (where.ObjectNumber == reference.ObjectNumber) widget = named; else changed[where.ObjectNumber] = named;
                return;
            }
            if (!at.TryGetValue(N("Parent"), out PdfObject? parent) || parent is not PdfIndirectReference up || Resolve(document, up) is not PdfDictionary above) return;
            (at, where) = (changed.GetValueOrDefault(up.ObjectNumber, above), up);
        }
    }
}
