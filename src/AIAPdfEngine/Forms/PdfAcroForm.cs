using System.Text;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Navigation;

namespace AIAPdfEngine.Forms;

/// <summary>Interactive form (AcroForm) of a document: create fields, fill existing forms and flatten them.</summary>
public class PdfAcroForm
{
    private readonly PdfDocument _doc;
    private readonly PdfDictionary _dict;
    private readonly Dictionary<string, PdfFormField> _fields = new();
    internal readonly PdfFont Helv = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
    internal readonly PdfFont ZapfDingbats = PdfFontFactory.CreateFont(StandardFonts.ZAPFDINGBATS);

    private PdfAcroForm(PdfDocument doc, PdfDictionary dict)
    {
        _doc = doc;
        _dict = dict;
        if (_dict.GetAsArray(PdfName.Fields) is { } fields)
            foreach (var f in fields.OfType<PdfDictionary>()) Collect(f, null);
    }

    /// <summary>Returns the document's form, creating it when <paramref name="createIfMissing"/> is true.</summary>
    public static PdfAcroForm? GetAcroForm(PdfDocument doc, bool createIfMissing)
    {
        var cat = doc.GetCatalog().GetPdfObject();
        var dict = cat.GetAsDictionary(PdfName.AcroForm);
        if (dict == null)
        {
            if (!createIfMissing) return null;
            dict = new PdfDictionary().MakeIndirect();
            dict.Put(PdfName.Fields, new PdfArray());
            cat.Put(PdfName.AcroForm, dict);
        }
        var form = new PdfAcroForm(doc, dict);
        var dr = dict.GetAsDictionary("DR") ?? new PdfDictionary();
        var fonts = dr.GetAsDictionary(PdfName.Font) ?? new PdfDictionary();
        if (!fonts.ContainsKey("Helv")) fonts.Put("Helv", form.Helv.GetPdfObject(doc));
        if (!fonts.ContainsKey("ZaDb")) fonts.Put("ZaDb", form.ZapfDingbats.GetPdfObject(doc));
        dr.Put(PdfName.Font, fonts);
        dict.Put("DR", dr);
        if (!dict.ContainsKey("DA")) dict.Put("DA", new PdfString("/Helv 0 Tf 0 g"));
        return form;
    }

    public PdfDictionary GetPdfObject() => _dict;
    public PdfDocument GetPdfDocument() => _doc;

    private void Collect(PdfDictionary f, string? parentName)
    {
        var t = f.GetAsString("T")?.GetValue();
        string? full = t == null ? parentName : parentName == null ? t : parentName + "." + t;
        var kids = f.GetAsArray(PdfName.Kids);
        bool hasNamedKids = kids != null && kids.OfType<PdfDictionary>().Any(k => k.ContainsKey("T"));
        if (full != null && !hasNamedKids) _fields[full] = new PdfFormField(this, f, full);
        if (hasNamedKids) foreach (var k in kids!.OfType<PdfDictionary>()) Collect(k, full);
    }

    /// <summary>Adds a field and its widget(s) to the page (defaults to the first page).</summary>
    public PdfAcroForm AddField(PdfFormField field, PdfPage? page = null)
    {
        page ??= _doc.GetNumberOfPages() > 0 ? _doc.GetFirstPage() : _doc.AddNewPage();
        _dict.GetAsArray(PdfName.Fields)!.Add(field.GetPdfObject());
        foreach (var w in field.Widgets())
        {
            w.Put(PdfName.P, page.GetPdfObject());
            var annots = page.GetPdfObject().GetAsArray(PdfName.Annots);
            if (annots == null) { annots = new PdfArray(); page.GetPdfObject().Put(PdfName.Annots, annots); }
            if (!annots.Contains(w)) annots.Add(w);
        }
        field.Form = this;
        field.BuildButtonStates();
        field.RegenerateAppearance();
        _fields[field.GetFieldName()] = field;
        return this;
    }

    public IDictionary<string, PdfFormField> GetAllFormFields() => _fields;
    public PdfFormField? GetField(string name) => _fields.GetValueOrDefault(name);

    public PdfAcroForm SetNeedAppearances(bool need)
    {
        _dict.Put("NeedAppearances", new PdfBoolean(need));
        return this;
    }

    /// <summary>Removes a field (and its widgets) from the form and pages.</summary>
    public bool RemoveField(string name)
    {
        if (!_fields.Remove(name, out var f)) return false;
        RemoveFromTree(_dict.GetAsArray(PdfName.Fields)!, f.GetPdfObject());
        foreach (var w in f.Widgets()) RemoveWidget(w);
        return true;
    }

    private static bool RemoveFromTree(PdfArray arr, PdfDictionary target)
    {
        if (arr.Remove(target)) return true;
        foreach (var d in arr.OfType<PdfDictionary>())
            if (d.GetAsArray(PdfName.Kids) is { } k && RemoveFromTree(k, target)) return true;
        return false;
    }

    private void RemoveWidget(PdfDictionary w)
    {
        for (int i = 1; i <= _doc.GetNumberOfPages(); i++)
            _doc.GetPage(i).GetPdfObject().GetAsArray(PdfName.Annots)?.Remove(w);
    }

    /// <summary>Draws every field's appearance into the page content and removes the interactive form.</summary>
    public void FlattenFields()
    {
        foreach (var f in _fields.Values)
        {
            foreach (var w in f.Widgets())
            {
                var pageDict = w.GetAsDictionary(PdfName.P);
                int pn = pageDict != null ? _doc.GetPageNumber(pageDict) : 0;
                if (pn <= 0)
                {
                    for (int i = 1; i <= _doc.GetNumberOfPages() && pn <= 0; i++)
                        if (_doc.GetPage(i).GetPdfObject().GetAsArray(PdfName.Annots)?.Contains(w) == true) pn = i;
                }
                if (pn <= 0) continue;
                var ap = w.GetAsDictionary(PdfName.AP)?.Get(PdfName.N);
                PdfStream? stream = ap as PdfStream;
                if (ap is PdfDictionary states && ap is not PdfStream)
                {
                    var asName = w.GetAsName("AS")?.Value ?? "Off";
                    stream = states.GetAsStream(asName);
                }
                int flags = w.GetAsInt("F") ?? 0;
                if (stream != null && (flags & 2) == 0)
                {
                    var rect = w.GetAsArray(PdfName.Rect)!.ToRectangle();
                    var bbox = stream.GetAsArray(PdfName.BBox)?.ToRectangle() ?? new Rectangle(rect.GetWidth(), rect.GetHeight());
                    stream.Put(PdfName.Type, PdfName.XObject);
                    stream.Put(PdfName.Subtype, PdfName.Form);
                    var xo = new PdfFormXObject(stream);
                    var canvas = new PdfCanvas(_doc.GetPage(pn));
                    float sx = bbox.GetWidth() == 0 ? 1 : rect.GetWidth() / bbox.GetWidth(), sy = bbox.GetHeight() == 0 ? 1 : rect.GetHeight() / bbox.GetHeight();
                    canvas.AddXObjectWithTransformationMatrix(xo, sx, 0, 0, sy, rect.GetX() - bbox.GetX() * sx, rect.GetY() - bbox.GetY() * sy);
                }
                RemoveWidget(w);
            }
        }
        _fields.Clear();
        _doc.GetCatalog().GetPdfObject().Remove(PdfName.AcroForm);
    }
}

/// <summary>A form field (text, check box, radio group, choice or push button).</summary>
public class PdfFormField
{
    internal PdfAcroForm? Form;
    private readonly PdfDictionary _dict;
    private string _name;

    public const int FF_READ_ONLY = 1, FF_REQUIRED = 2, FF_NO_EXPORT = 4;
    public const int FF_MULTILINE = 1 << 12, FF_PASSWORD = 1 << 13, FF_DO_NOT_SCROLL = 1 << 23, FF_COMB = 1 << 24;
    public const int FF_NO_TOGGLE_TO_OFF = 1 << 14, FF_RADIO = 1 << 15, FF_PUSH_BUTTON = 1 << 16;
    public const int FF_COMBO = 1 << 17, FF_EDIT = 1 << 18, FF_SORT = 1 << 19, FF_MULTI_SELECT = 1 << 21;

    internal PdfFormField(PdfAcroForm? form, PdfDictionary dict, string name)
    {
        Form = form; _dict = dict; _name = name;
        if (form != null) LoadAppearanceSettings();
    }

    private void LoadAppearanceSettings()
    {
        var w = Widgets().FirstOrDefault();
        var mk = w?.GetAsDictionary("MK");
        BorderColor = ToColor(mk?.GetAsArray("BC"));
        BackgroundColor = ToColor(mk?.GetAsArray("BG"));
        BorderWidth = w?.GetAsDictionary("BS")?.GetAsFloat("W") ?? (BorderColor != null ? 1 : 0);
        Justification = (Inherited("Q") as PdfNumber)?.IntValue() ?? 0;
        var da = (Inherited("DA") as PdfString)?.GetValue() ?? "";
        var m = System.Text.RegularExpressions.Regex.Match(da, @"([\d.]+)\s+Tf");
        if (m.Success) FontSize = float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Color? ToColor(PdfArray? a)
    {
        if (a == null) return null;
        var v = a.ToFloatArray();
        return v.Length switch { 1 => new DeviceGray(v[0]), 3 => new DeviceRgb(v[0], v[1], v[2]), 4 => new DeviceCmyk(v[0], v[1], v[2], v[3]), _ => null };
    }

    public PdfDictionary GetPdfObject() => _dict;
    public string GetFieldName() => _name;
    public string? GetFormType() => Inherited("FT") is PdfName n ? n.Value : null;
    public int GetFieldFlags() => (Inherited("Ff") as PdfNumber)?.IntValue() ?? 0;
    public PdfFormField SetFieldFlags(int flags) { _dict.Put("Ff", new PdfNumber(flags)); return this; }
    public PdfFormField SetFieldFlag(int flag, bool on = true) => SetFieldFlags(on ? GetFieldFlags() | flag : GetFieldFlags() & ~flag);
    public PdfFormField SetReadOnly(bool ro) => SetFieldFlag(FF_READ_ONLY, ro);
    public PdfFormField SetRequired(bool req) => SetFieldFlag(FF_REQUIRED, req);
    public bool IsReadOnly() => (GetFieldFlags() & FF_READ_ONLY) != 0;
    public bool IsMultiline() => (GetFieldFlags() & FF_MULTILINE) != 0;

    private PdfObject? Inherited(PdfName key)
    {
        var d = _dict;
        for (int guard = 0; d != null && guard < 32; guard++)
        {
            var v = d.Get(key);
            if (v != null) return v;
            d = d.GetAsDictionary(PdfName.Parent);
        }
        return null;
    }

    internal IEnumerable<PdfDictionary> Widgets()
    {
        var kids = _dict.GetAsArray(PdfName.Kids);
        if (kids != null && kids.Size() > 0) return kids.OfType<PdfDictionary>();
        return new[] { _dict };
    }

    public string GetValueAsString()
    {
        var v = Inherited("V");
        return v switch { PdfString s => s.GetValue(), PdfName n => n.Value, PdfArray a => string.Join(",", a.OfType<PdfString>().Select(x => x.GetValue())), _ => "" };
    }

    /// <summary>Sets the value and regenerates the appearance. For check boxes use the "on" state name (e.g. "Yes") or "Off".</summary>
    public PdfFormField SetValue(string value)
    {
        var ft = GetFormType();
        if (ft == "Btn")
        {
            if ((GetFieldFlags() & FF_PUSH_BUTTON) != 0) return this;
            var name = new PdfName(string.IsNullOrEmpty(value) ? "Off" : value);
            _dict.Put("V", name);
            foreach (var w in Widgets())
            {
                var states = w.GetAsDictionary(PdfName.AP)?.GetAsDictionary(PdfName.N);
                bool has = states != null && states.ContainsKey(name);
                w.Put("AS", has ? name : new PdfName("Off"));
            }
            return this;
        }
        _dict.Put("V", new PdfString(value));
        RegenerateAppearance();
        return this;
    }

    // ---- appearance -------------------------------------------------------------------------------

    internal Color? BorderColor = ColorConstants.BLACK;
    internal Color? BackgroundColor;
    internal float BorderWidth = 1;
    internal float FontSize;  // 0 = auto
    internal Color TextColor = ColorConstants.BLACK;
    internal int Justification; // 0 left, 1 centre, 2 right

    public PdfFormField SetBorderColor(Color? c) { BorderColor = c; UpdateMk(); RegenerateAppearance(); return this; }
    public PdfFormField SetBackgroundColor(Color? c) { BackgroundColor = c; UpdateMk(); RegenerateAppearance(); return this; }
    public PdfFormField SetBorderWidth(float w) { BorderWidth = w; foreach (var wd in Widgets()) wd.Put("BS", new PdfDictionary().Put("W", new PdfNumber(w))); RegenerateAppearance(); return this; }
    public PdfFormField SetFontSize(float size) { FontSize = size; UpdateDa(); RegenerateAppearance(); return this; }
    public PdfFormField SetColor(Color c) { TextColor = c; UpdateDa(); RegenerateAppearance(); return this; }
    /// <summary>0 = left, 1 = centre, 2 = right.</summary>
    public PdfFormField SetJustification(int q) { Justification = q; _dict.Put("Q", new PdfNumber(q)); RegenerateAppearance(); return this; }
    public PdfFormField SetMaxLen(int len) { _dict.Put("MaxLen", new PdfNumber(len)); return this; }
    public PdfFormField SetAction(PdfAction a) { foreach (var w in Widgets()) w.Put(PdfName.A, a.GetPdfObject()); return this; }
    public PdfFormField SetToolTip(string tip) { _dict.Put("TU", new PdfString(tip)); return this; }

    private void UpdateDa()
    {
        var (r, g, b) = TextColor.ToRgb();
        _dict.Put("DA", new PdfString($"/Helv {PdfNumber.Format(FontSize)} Tf {PdfNumber.Format(r)} {PdfNumber.Format(g)} {PdfNumber.Format(b)} rg"));
    }

    private void UpdateMk()
    {
        foreach (var w in Widgets())
        {
            var mk = w.GetAsDictionary("MK") ?? new PdfDictionary();
            if (BorderColor != null) { var (r, g, b) = BorderColor.ToRgb(); mk.Put("BC", new PdfArray(r, g, b)); } else mk.Remove("BC");
            if (BackgroundColor != null) { var (r, g, b) = BackgroundColor.ToRgb(); mk.Put("BG", new PdfArray(r, g, b)); } else mk.Remove("BG");
            w.Put("MK", mk);
        }
    }

    internal void RegenerateAppearance()
    {
        if (Form == null) return;
        var ft = GetFormType();
        foreach (var w in Widgets())
        {
            var rect = w.GetAsArray(PdfName.Rect)?.ToRectangle();
            if (rect == null) continue;
            if (ft == "Tx" || ft == "Ch") w.Put(PdfName.AP, new PdfDictionary().Put(PdfName.N, TextAppearance(rect, ft == "Ch")));
            else if (ft == "Btn" && (GetFieldFlags() & FF_PUSH_BUTTON) != 0)
                w.Put(PdfName.AP, new PdfDictionary().Put(PdfName.N, ButtonAppearance(rect, w.GetAsDictionary("MK")?.GetAsString("CA")?.GetValue() ?? "")));
        }
    }

    private (PdfFormXObject xo, PdfCanvas canvas) NewAppearance(Rectangle rect)
    {
        var xo = new PdfFormXObject(new Rectangle(0, 0, rect.GetWidth(), rect.GetHeight()));
        var c = new PdfCanvas(xo, Form!.GetPdfDocument());
        return (xo, c);
    }

    private void DrawBox(PdfCanvas c, float w, float h, bool round = false)
    {
        if (BackgroundColor != null)
        {
            c.SaveState().SetFillColor(BackgroundColor);
            if (round) c.Circle(w / 2, h / 2, Math.Min(w, h) / 2 - BorderWidth / 2); else c.Rectangle(0, 0, w, h);
            c.Fill().RestoreState();
        }
        if (BorderColor != null && BorderWidth > 0)
        {
            c.SaveState().SetStrokeColor(BorderColor).SetLineWidth(BorderWidth);
            if (round) c.Circle(w / 2, h / 2, Math.Min(w, h) / 2 - BorderWidth / 2); else c.Rectangle(BorderWidth / 2, BorderWidth / 2, w - BorderWidth, h - BorderWidth);
            c.Stroke().RestoreState();
        }
    }

    private PdfStream TextAppearance(Rectangle rect, bool choice)
    {
        var (xo, c) = NewAppearance(rect);
        float w = rect.GetWidth(), h = rect.GetHeight();
        DrawBox(c, w, h);
        var font = Form!.Helv;
        string value = GetValueAsString();
        bool password = (GetFieldFlags() & FF_PASSWORD) != 0;
        if (password) value = new string('*', value.Length);
        bool multiline = IsMultiline() || (choice && (GetFieldFlags() & FF_COMBO) == 0);
        float pad = BorderWidth + 2;
        float size = FontSize > 0 ? FontSize : multiline ? 12 : Math.Max(4, Math.Min(12, (h - 2 * pad) * 0.75f));
        c.BeginMarkedContent("Tx").SaveState().Rectangle(pad / 2, pad / 2, w - pad, h - pad).Clip().EndPath();
        if (choice && (GetFieldFlags() & FF_COMBO) == 0)
        {
            // list box: draw every option, highlight the selected one
            var opts = Options();
            float y = h - pad;
            foreach (var o in opts)
            {
                if (o == value) c.SaveState().SetFillColor(new DeviceRgb(153, 193, 218)).Rectangle(pad, y - size * 1.15f, w - 2 * pad, size * 1.15f).Fill().RestoreState();
                c.BeginText().SetFontAndSize(font, size).SetFillColor(TextColor).MoveText(pad + 1, y - size).ShowText(o).EndText();
                y -= size * 1.15f;
            }
        }
        else if (multiline)
        {
            float y = h - pad - size;
            foreach (var line in Wrap(value, font, size, w - 2 * pad - 2))
            {
                c.BeginText().SetFontAndSize(font, size).SetFillColor(TextColor).MoveText(pad + 1, y).ShowText(line).EndText();
                y -= size * 1.15f;
            }
        }
        else
        {
            float tw = font.GetWidth(value, size);
            float x = Justification == 1 ? (w - tw) / 2 : Justification == 2 ? w - pad - 1 - tw : pad + 1;
            float y = (h - size * 0.72f) / 2;
            int maxLen = _dict.GetAsInt("MaxLen") ?? 0;
            if ((GetFieldFlags() & FF_COMB) != 0 && maxLen > 0)
            {
                float cell = w / maxLen;
                for (int i = 0; i < value.Length && i < maxLen; i++)
                {
                    var ch = value[i].ToString();
                    c.BeginText().SetFontAndSize(font, size).SetFillColor(TextColor).MoveText(i * cell + (cell - font.GetWidth(ch, size)) / 2, y).ShowText(ch).EndText();
                }
            }
            else c.BeginText().SetFontAndSize(font, size).SetFillColor(TextColor).MoveText(x, y).ShowText(value).EndText();
        }
        c.RestoreState().EndMarkedContent();
        xo.Flush();
        return xo.GetPdfObject();
    }

    private PdfStream ButtonAppearance(Rectangle rect, string caption)
    {
        var (xo, c) = NewAppearance(rect);
        float w = rect.GetWidth(), h = rect.GetHeight();
        DrawBox(c, w, h);
        var font = Form!.Helv;
        float size = FontSize > 0 ? FontSize : Math.Min(12, h * 0.6f);
        float tw = font.GetWidth(caption, size);
        c.BeginText().SetFontAndSize(font, size).SetFillColor(TextColor).MoveText((w - tw) / 2, (h - size * 0.72f) / 2).ShowText(caption).EndText();
        xo.Flush();
        return xo.GetPdfObject();
    }

    internal PdfStream CheckAppearance(Rectangle rect, bool on, string style)
    {
        var (xo, c) = NewAppearance(rect);
        float w = rect.GetWidth(), h = rect.GetHeight();
        bool round = style == "circle";
        DrawBox(c, w, h, round);
        if (on)
        {
            if (round)
            {
                c.SetFillColor(TextColor).Circle(w / 2, h / 2, Math.Min(w, h) * 0.22f).Fill();
            }
            else
            {
                // Vector marks: independent of ZapfDingbats availability in the viewer.
                float s = Math.Min(w, h), ox = (w - s) / 2, oy = (h - s) / 2;
                c.SaveState().SetFillColor(TextColor).SetStrokeColor(TextColor);
                switch (style)
                {
                    case "cross":
                        c.SetLineWidth(s * 0.12f).SetLineCapStyle(LineCapStyle.ROUND)
                            .MoveTo(ox + s * 0.25, oy + s * 0.25).LineTo(ox + s * 0.75, oy + s * 0.75)
                            .MoveTo(ox + s * 0.25, oy + s * 0.75).LineTo(ox + s * 0.75, oy + s * 0.25).Stroke();
                        break;
                    case "square":
                        c.Rectangle(ox + s * 0.25, oy + s * 0.25, s * 0.5, s * 0.5).Fill();
                        break;
                    default:
                        c.SetLineWidth(s * 0.13f).SetLineCapStyle(LineCapStyle.ROUND).SetLineJoinStyle(LineJoinStyle.ROUND)
                            .MoveTo(ox + s * 0.22, oy + s * 0.52).LineTo(ox + s * 0.42, oy + s * 0.28).LineTo(ox + s * 0.80, oy + s * 0.74).Stroke();
                        break;
                }
                c.RestoreState();
            }
        }
        xo.Flush();
        return xo.GetPdfObject();
    }

    internal List<string> Options()
    {
        var opt = Inherited("Opt") as PdfArray;
        if (opt == null) return new List<string>();
        return opt.Select(o => o is PdfArray pair && pair.Size() > 1 ? (pair.Get(1) as PdfString)?.GetValue() ?? "" : (o as PdfString)?.GetValue() ?? "").ToList();
    }

    private static IEnumerable<string> Wrap(string text, PdfFont font, float size, float width)
    {
        foreach (var para in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = new StringBuilder();
            foreach (var word in para.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (font.GetWidth(candidate, size) > width && line.Length > 0) { yield return line.ToString(); line.Clear().Append(word); }
                else { line.Clear().Append(candidate); }
            }
            yield return line.ToString();
        }
    }

    // ---- factories (iText 7.1 style) ----------------------------------------------------------------

    private static PdfDictionary NewWidget(Rectangle rect, string? name, string ft)
    {
        var d = new PdfDictionary().MakeIndirect();
        d.Put(PdfName.Type, PdfName.Annot);
        d.Put(PdfName.Subtype, new PdfName("Widget"));
        d.Put(PdfName.Rect, new PdfArray(rect));
        d.Put("F", new PdfNumber(4));
        if (name != null) d.Put("T", new PdfString(name));
        if (ft.Length > 0) d.Put("FT", new PdfName(ft));
        d.Put("MK", new PdfDictionary().Put("BC", new PdfArray(0, 0, 0)));
        return d;
    }

    public static PdfFormField CreateText(PdfDocument doc, Rectangle rect, string name, string value = "", bool multiline = false)
    {
        var d = NewWidget(rect, name, "Tx");
        var f = new PdfFormField(null, d, name);
        if (multiline) f.SetFieldFlags(FF_MULTILINE);
        f.UpdateDa();
        d.Put("V", new PdfString(value));
        return f;
    }

    public static PdfFormField CreateMultilineText(PdfDocument doc, Rectangle rect, string name, string value = "") => CreateText(doc, rect, name, value, true);

    public static PdfFormField CreatePassword(PdfDocument doc, Rectangle rect, string name) => CreateText(doc, rect, name).SetFieldFlags(FF_PASSWORD);

    /// <summary>Check box; <paramref name="style"/> = check | cross | circle | square.</summary>
    public static PdfFormField CreateCheckBox(PdfDocument doc, Rectangle rect, string name, bool isChecked, string style = "check")
    {
        var d = NewWidget(rect, name, "Btn");
        var f = new PdfFormField(null, d, name) { _checkStyle = style };
        d.Put("V", new PdfName(isChecked ? "Yes" : "Off"));
        d.Put("AS", new PdfName(isChecked ? "Yes" : "Off"));
        d.GetAsDictionary("MK")!.Put("CA", new PdfString(style switch { "cross" => "8", "circle" => "l", "square" => "n", _ => "4" }));
        d.Put("DA", new PdfString("/ZaDb 0 Tf 0 g"));
        return f;
    }

    private string _checkStyle = "check";
    private readonly List<(PdfDictionary widget, string value)> _pendingRadios = new();

    /// <summary>Radio group; add buttons with <see cref="CreateRadioButton"/>.</summary>
    public static PdfFormField CreateRadioGroup(PdfDocument doc, string name, string selectedValue)
    {
        var d = new PdfDictionary().MakeIndirect();
        d.Put("FT", new PdfName("Btn"));
        d.Put("T", new PdfString(name));
        d.Put("Ff", new PdfNumber(FF_RADIO | FF_NO_TOGGLE_TO_OFF));
        d.Put("V", new PdfName(string.IsNullOrEmpty(selectedValue) ? "Off" : selectedValue));
        d.Put(PdfName.Kids, new PdfArray());
        return new PdfFormField(null, d, name) { _checkStyle = "circle" };
    }

    public static PdfFormField CreateRadioButton(PdfDocument doc, Rectangle rect, PdfFormField group, string value)
    {
        var w = NewWidget(rect, null, "");
        w.Put(PdfName.Parent, group._dict);
        string selected = group.GetValueAsString();
        w.Put("AS", new PdfName(selected == value ? value : "Off"));
        group._dict.GetAsArray(PdfName.Kids)!.Add(w);
        group._pendingRadios.Add((w, value));
        return new PdfFormField(null, w, group._name);
    }

    public static PdfFormField CreateComboBox(PdfDocument doc, Rectangle rect, string name, string value, string[] options, bool editable = false)
    {
        var d = NewWidget(rect, name, "Ch");
        var f = new PdfFormField(null, d, name);
        f.SetFieldFlags(FF_COMBO | (editable ? FF_EDIT : 0));
        d.Put("Opt", new PdfArray(options.Select(o => (PdfObject)new PdfString(o))));
        d.Put("V", new PdfString(value));
        f.UpdateDa();
        return f;
    }

    public static PdfFormField CreateList(PdfDocument doc, Rectangle rect, string name, string value, string[] options, bool multiSelect = false)
    {
        var d = NewWidget(rect, name, "Ch");
        var f = new PdfFormField(null, d, name);
        f.SetFieldFlags(multiSelect ? FF_MULTI_SELECT : 0);
        d.Put("Opt", new PdfArray(options.Select(o => (PdfObject)new PdfString(o))));
        d.Put("V", new PdfString(value));
        f.UpdateDa();
        return f;
    }

    public static PdfFormField CreatePushButton(PdfDocument doc, Rectangle rect, string name, string caption)
    {
        var d = NewWidget(rect, name, "Btn");
        var f = new PdfFormField(null, d, name);
        f.SetFieldFlags(FF_PUSH_BUTTON);
        d.GetAsDictionary("MK")!.Put("CA", new PdfString(caption));
        f.BackgroundColor = ColorConstants.LIGHT_GRAY;
        f.UpdateMk();
        f.UpdateDa();
        return f;
    }

    /// <summary>Called by <see cref="PdfAcroForm.AddField"/> for button fields whose appearances depend on the form fonts.</summary>
    internal void BuildButtonStates()
    {
        if (GetFormType() != "Btn" || (GetFieldFlags() & FF_PUSH_BUTTON) != 0) return;
        if ((GetFieldFlags() & FF_RADIO) != 0)
        {
            foreach (var (w, value) in _pendingRadios)
            {
                var rect = w.GetAsArray(PdfName.Rect)!.ToRectangle();
                var states = new PdfDictionary().Put(new PdfName(value), CheckAppearance(rect, true, "circle")).Put("Off", CheckAppearance(rect, false, "circle"));
                w.Put(PdfName.AP, new PdfDictionary().Put(PdfName.N, states));
                w.GetAsDictionary("MK")!.Put("CA", new PdfString("l"));
            }
            _pendingRadios.Clear();
            return;
        }
        var r = _dict.GetAsArray(PdfName.Rect)?.ToRectangle();
        if (r == null) return;
        var st = new PdfDictionary().Put("Yes", CheckAppearance(r, true, _checkStyle)).Put("Off", CheckAppearance(r, false, _checkStyle));
        _dict.Put(PdfName.AP, new PdfDictionary().Put(PdfName.N, st));
    }
}
