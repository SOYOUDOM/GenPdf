using System.Globalization;
using AIAPdfEngine.Forms;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;
using AIAPdfEngine.Layout.Renderer;

namespace AIAPdfEngine.Html;

/// <summary>
/// HTML form controls (input, select, textarea, button, progress, meter) drawn like Chrome's print-to-PDF, and replaced
/// elements without printable content (canvas, iframe, video): boxes of their size, a video's poster image.
/// With <see cref="ConverterProperties.SetCreateAcroForm"/> the controls become interactive AcroForm fields.
/// </summary>
internal sealed partial class HtmlBuilder
{
    private static readonly DeviceRgb ControlBorder = new(0x76, 0x76, 0x76), ControlAccent = new(0x00, 0x75, 0xFF),
        ControlFace = new(0xEF, 0xEF, 0xEF), Placeholder = new(0x75, 0x75, 0x75), MeterGood = new(0x10, 0x7C, 0x10);

    /// <summary>Chrome's UA styles of form controls (the 2px inset borders of native controls are drawn as 1px lines,
    /// the other pixel is padding, so the boxes have Chrome's sizes).</summary>
    internal const string FormUserAgentCss = @"
input, select, textarea, button { display: inline-block; font-size: 13.333px; font-family: Arial; font-weight: normal; font-style: normal;
  color: black; line-height: normal; text-indent: 0; text-transform: none; letter-spacing: normal; word-spacing: normal; text-align: start }
input { border: 1px solid #767676; padding: 2px 3px; background-color: white; border-radius: 2px }
input[type=checkbox], input[type=radio] { margin: 3px 3px 3px 4px; padding: 0; border: 0; background-color: transparent; border-radius: 0 }
input[type=radio] { margin: 3px 3px 0 5px }
input[type=submit], input[type=button], input[type=reset], button { border: 1px solid #767676; padding: 2px 7px; background-color: #efefef; text-align: center; border-radius: 2px }
input[type=color] { padding: 1px 2px; background-color: #efefef }
input[type=range] { margin: 2px; padding: 0; border: 0; background-color: transparent }
input[type=hidden] { display: none }
select { border: 1px solid #767676; padding: 1px 0; background-color: white; border-radius: 0 }
textarea { border: 1px solid #767676; padding: 2px; font-family: monospace; background-color: white; white-space: pre-wrap }
progress { display: inline-block; width: 10em; height: 1em }
meter { display: inline-block; width: 5em; height: 1em }
iframe { border: 2px inset #767676 }
";

    private float Px(float v) => v * CssValues.PxToPt;

    /// <summary>Average and maximum character width (em) as Chrome uses them for input size / textarea cols: OS/2
    /// xAvgCharWidth and the font bounding box; the standard 14 fonts take the values of their Liberation equivalents.</summary>
    private static (float avg, float max) CharWidths(PdfFont f)
    {
        if (f is PdfType0Font t0 && t0.Ttf is { } ttf && ttf.AvgCharWidth > 0)
            return (ttf.AvgCharWidth / 1000f, (ttf.BBox[2] - ttf.BBox[0]) / 1000f);
        var name = f.GetFontName();
        if (name.StartsWith("Courier", StringComparison.Ordinal)) return (0.6f, 1.2246f);
        if (name.StartsWith("Times", StringComparison.Ordinal)) return (0.5488f, 1.8223f);
        return (0.5796f, 1.8457f);
    }

    private float HSpace(ComputedStyle st, float avail) =>
        (st.Length("padding-left", avail) ?? 0) + (st.Length("padding-right", avail) ?? 0) +
        (BorderOf(st, "left")?.GetWidth() ?? 0) + (BorderOf(st, "right")?.GetWidth() ?? 0);

    private float VSpace(ComputedStyle st, float avail) =>
        (st.Length("padding-top", avail) ?? 0) + (st.Length("padding-bottom", avail) ?? 0) +
        (BorderOf(st, "top")?.GetWidth() ?? 0) + (BorderOf(st, "bottom")?.GetWidth() ?? 0);

    private static bool HasCss(ComputedStyle st, string prop) => st.Get(prop) is { } v && v != "auto";

    /// <summary>Distance from a single-line control's bottom edge to its text baseline (Blink: rounded px descent).</summary>
    private float TextBaseline(ComputedStyle st, float avail)
    {
        var font = FontFor(st).font;
        float sizePx = st.FontSize / CssValues.PxToPt;
        float desc = _props.PdfHtml ? -font.GetDescent(st.FontSize) : Px((float)Math.Round(-font.GetDescent(sizePx)));
        return desc + (st.Length("padding-bottom", avail) ?? 0) + (BorderOf(st, "bottom")?.GetWidth() ?? 0);
    }

    private InlineBox? FormControl(HtmlNode n, ComputedStyle st, float avail)
    {
        string type = n.Tag == "input" ? (n.Attr("type") ?? "text").Trim().ToLowerInvariant() : n.Tag ?? "";
        if (type == "hidden") return null;
        if (type == "image")
        {
            var img = ImageOf(n, st, avail);
            if (img == null) return null;
            var idiv = new Div().Add(img);
            ApplyBox(idiv, st, avail, image: true);
            return new InlineBox(idiv);
        }
        var div = new Div();
        ApplyBox(div, st, avail);
        var font = FontFor(st).font;
        float fs = st.FontSize, fsPx = fs / CssValues.PxToPt;
        bool acro = _props.CreateAcroForm;
        var (avg, max) = CharWidths(font);
        float RoundPx(float em) => Px((float)Math.Round(em * fsPx));
        string name = n.Attr("name") is { Length: > 0 } nm ? nm : n.Id.Length > 0 ? n.Id : type;
        bool disabled = n.Attr("disabled") != null, readOnly = n.Attr("readonly") != null || disabled;

        switch (type)
        {
            case "checkbox":
            case "radio":
            {
                if (!HasCss(st, "width")) div.SetWidth(Px(13));
                if (!HasCss(st, "height")) div.SetMinHeight(Px(13));
                bool on = n.Attr("checked") != null, radio = type == "radio";
                var (value, groupValue) = radio ? RadioValues(n, name) : (n.Attr("value") ?? "on", "");
                div.OnPlaced = b =>
                {
                    if (acro) AddCheckField(b, radio, name, value, on, groupValue, readOnly);
                    else DrawCheck(b.Canvas, b.Local, radio, on, disabled);
                };
                // Chrome: the box's bottom border edge sits on the baseline, whatever its bottom margin
                return new InlineBox(div) { Baseline = st.Length("margin-bottom", avail) ?? 0 };
            }
            case "progress":
            case "meter":
            {
                float.TryParse(n.Attr("max"), NumberStyles.Float, CultureInfo.InvariantCulture, out var mx);
                float.TryParse(n.Attr("min"), NumberStyles.Float, CultureInfo.InvariantCulture, out var mn);
                bool hasValue = float.TryParse(n.Attr("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v);
                if (type == "progress") { mn = 0; if (mx <= 0) mx = 1; } else if (mx <= mn) mx = mn + 1;
                float frac = hasValue ? Math.Max(0, Math.Min(1, (v - mn) / (mx - mn))) : type == "meter" ? 0 : -1;
                if (!HasCss(st, "height")) div.SetMinHeight(fs);
                bool meter = type == "meter";
                div.OnPlaced = b => DrawBar(b.Canvas, b.Local, frac, meter);
                return new InlineBox(div) { Baseline = 0.2f * fs };
            }
            case "range":
            {
                float.TryParse(n.Attr("max"), NumberStyles.Float, CultureInfo.InvariantCulture, out var mx);
                float.TryParse(n.Attr("min"), NumberStyles.Float, CultureInfo.InvariantCulture, out var mn);
                if (n.Attr("max") == null) mx = 100;
                if (mx <= mn) mx = mn + 1;
                float v = float.TryParse(n.Attr("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var vv) ? vv : (mn + mx) / 2;
                if (!HasCss(st, "width")) div.SetWidth(Px(129));
                if (!HasCss(st, "height")) div.SetMinHeight(Px(16));
                float frac = Math.Max(0, Math.Min(1, (v - mn) / (mx - mn)));
                div.OnPlaced = b => DrawRange(b.Canvas, b.Local, frac);
                return new InlineBox(div);
            }
            case "color":
            {
                var color = CssValues.ParseColor(n.Attr("value") ?? "#000000", out _) ?? ColorConstants.BLACK;
                if (!HasCss(st, "width")) div.SetWidth(Px(50));
                if (!HasCss(st, "height")) div.SetMinHeight(Px(27));
                div.OnPlaced = b =>
                {
                    var r = b.Local;
                    float inset = Px(6);
                    b.Canvas.SaveState().SetFillColor(color).SetStrokeColor(ControlBorder).SetLineWidth(Px(1))
                        .Rectangle(r.GetX() + inset, r.GetY() + inset, Math.Max(0, r.GetWidth() - 2 * inset), Math.Max(0, r.GetHeight() - 2 * inset))
                        .FillStroke().RestoreState();
                };
                return new InlineBox(div);
            }
        }

        // text-like controls, buttons, select, textarea: a box with one paragraph of text
        string text;
        bool placeholder = false, multiline = false, button = false, select = false;
        string[]? options = null;
        int listRows = 0;
        switch (type)
        {
            case "submit": case "reset": case "button":
                text = n.Tag == "button" ? n.InnerText.Trim() : n.Attr("value") ?? (type == "reset" ? "Reset" : type == "submit" ? "Submit" : "");
                button = true;
                break;
            case "file":
                text = "Choose File  No file chosen";
                button = true;
                break;
            case "select":
            {
                var opts = n.Descendants().Where(o => o.Tag == "option").ToList();
                options = opts.Select(o => (o.Attr("label") ?? o.InnerText).Trim()).ToArray();
                var sel = opts.LastOrDefault(o => o.Attr("selected") != null) ?? opts.FirstOrDefault();
                text = sel == null ? "" : (sel.Attr("label") ?? sel.InnerText).Trim();
                int.TryParse(n.Attr("size"), out listRows);
                if (n.Attr("multiple") != null && listRows <= 0) listRows = 4;
                if (listRows > 1)
                {
                    // a list box: the first rows of options, the selected ones highlighted
                    text = string.Join("\n", options.Take(listRows));
                    multiline = true;
                }
                select = true;
                break;
            }
            case "textarea":
                text = n.InnerText;
                if (text.StartsWith("\n", StringComparison.Ordinal)) text = text.Substring(1);
                if (text.Length == 0 && n.Attr("placeholder") is { } tph) { text = tph; placeholder = true; }
                multiline = true;
                break;
            default:
            {
                text = n.Attr("value") ?? "";
                if (type == "password") text = new string('•', text.Length);
                else if (type == "date" && DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    text = dt.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
                else if (type == "date" && text.Length == 0) { text = "mm/dd/yyyy"; placeholder = true; }
                if (text.Length == 0 && n.Attr("placeholder") is { } ph) { text = ph; placeholder = true; }
                break;
            }
        }

        // widths: CSS, else Chrome's intrinsic sizes
        if (!HasCss(st, "width"))
        {
            float hs = HSpace(st, avail);
            if (type == "textarea")
            {
                int cols = int.TryParse(n.Attr("cols"), out var c) && c > 0 ? c : 20;
                div.SetWidth(Px((float)Math.Ceiling(cols * avg * fsPx + 15)) + hs);
            }
            else if (select)
            {
                float widest = options!.Select(o => font.GetWidth(o, fs)).DefaultIfEmpty(0).Max();
                div.SetWidth((float)Math.Ceiling(widest / CssValues.PxToPt) * CssValues.PxToPt + Px(listRows > 1 ? 4 + 15 : 4 + 15) + hs);
            }
            else if (!button && type is not "date")
            {
                int size = int.TryParse(n.Attr("size"), out var sz) && sz > 0 ? sz : 20;
                div.SetWidth(size * RoundPx(avg) + (RoundPx(max) - RoundPx(avg)) + hs);
            }
            else if (type == "date") div.SetWidth(font.GetWidth("mm/dd/yyyy", fs) + Px(36) + hs);
        }
        if (type == "textarea" && !HasCss(st, "height"))
        {
            int rows = int.TryParse(n.Attr("rows"), out var r) && r > 0 ? r : 2;
            div.SetMinHeight(rows * LineHeightPx(st, font) + VSpace(st, avail));
        }
        if (listRows > 1 && !HasCss(st, "height")) div.SetMinHeight(listRows * LineHeightPx(st, font) + VSpace(st, avail));

        var ctx = NewInline(st);
        var p = ctx.P;
        if (select && listRows <= 1) p.SetPaddingLeft(Px(4)).SetPaddingRight(Px(15));
        if (button) p.SetTextAlignment(Layout.Properties.TextAlignment.CENTER);
        if (multiline) p.SetProperty(Property.LEADING, new Leading(Leading.FIXED, LineHeightPx(st, font)) { Css = true, PdfHtml = _props.PdfHtml });
        // single-line controls never wrap: their text runs past the box and is clipped like in the browser
        string shown = multiline ? text : text.Replace(' ', ' ');
        if (shown.Length == 0) shown = "​";
        var run = AddRun(p, shown, st, null);
        if (placeholder) run.SetFontColor(Placeholder);
        if (disabled) run.SetFontColor(new DeviceRgb(0x6D, 0x6D, 0x6D));
        bool field = acro && type != "file";
        if (field) run.SetFontColor(ColorConstants.BLACK, 0); // the field's own appearance shows the value
        div.Add(p);
        div.SetOverflow(OverflowPropertyValue.HIDDEN);

        if (type == "date" && !acro)
            div.OnPlaced = b =>
            {
                // the calendar button at the right
                var r = b.Local;
                float right = r.GetRight() - (BorderOf(st, "right")?.GetWidth() ?? 0) - (st.Length("padding-right", avail) ?? 0);
                float s = Px(10), x0 = right - s - Px(2), y0 = r.GetY() + (r.GetHeight() - s) / 2, u = Px(1);
                b.Canvas.SaveState().SetLineWidth(u * 1.2f).SetStrokeColor(ColorConstants.BLACK).SetFillColor(ColorConstants.BLACK)
                    .Rectangle(x0 + u / 2, y0 + u / 2, s - u, s - u * 1.5f).Stroke()
                    .Rectangle(x0, y0 + s - Px(3.5f), s, Px(3)).Fill().RestoreState();
            };
        else if (select || field || (acro && button))
        {
            string value = select && options != null && listRows <= 1 ? text : multiline ? text : n.Attr("value") ?? "";
            if (type == "password") value = n.Attr("value") ?? "";
            if (type == "date" && multiline == false && listRows <= 1) value = n.Attr("value") ?? "";
            var color = st.Color("color") ?? ColorConstants.BLACK;
            div.OnPlaced = b =>
            {
                if (select && !acro && listRows <= 1) DrawSelectArrow(b.Canvas, b.Local, st, avail);
                if (!acro) return;
                AddTextField(b, st, avail, type, name, placeholder ? "" : value, options, listRows, multiline, readOnly, fs, color,
                    button ? text : null, n.Attr("multiple") != null, n.Attr("maxlength"), n.Attr("title") ?? n.Attr("placeholder"));
            };
        }
        return new InlineBox(div) { Baseline = multiline ? 0 : TextBaseline(st, avail) };
    }

    /// <summary>The normal line height of a control's font in whole CSS px (Blink), as points.</summary>
    private float LineHeightPx(ComputedStyle st, PdfFont font)
    {
        float sizePx = st.FontSize / CssValues.PxToPt;
        if (st.Length("line-height") is float lh && st.Get("line-height") != "normal") return lh;
        float asc = font.GetAscent(sizePx), desc = -font.GetDescent(sizePx);
        if (font is PdfType1Font)
        {
            // the standard 14 fonts: the metrics of the Liberation fonts Chrome uses for them
            var name = font.GetFontName();
            (float a, float d) = name.StartsWith("Courier", StringComparison.Ordinal) ? (0.8333f, 0.3f)
                : name.StartsWith("Times", StringComparison.Ordinal) ? (0.8911f, 0.2163f) : (0.9052f, 0.2119f);
            asc = a * sizePx; desc = d * sizePx;
        }
        return Px((float)(Math.Round(asc) + Math.Round(desc)));
    }

    /// <summary>
    /// The export value of a radio button and the value of its group (the last checked button of that name in the form).
    /// PDF radio buttons need distinct values: repeated ones (e.g. no value attributes, all "on") get a suffix.
    /// </summary>
    private (string own, string selected) RadioValues(HtmlNode n, string name)
    {
        var scope = n.Parent;
        while (scope != null && scope.Tag != "form") scope = scope.Parent;
        if (scope == null) { scope = n; while (scope.Parent != null) scope = scope.Parent; }
        string own = n.Attr("value") ?? "on", selected = "";
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in scope.Descendants())
        {
            if (r.Tag != "input" || !(r.Attr("type") ?? "").Trim().Equals("radio", StringComparison.OrdinalIgnoreCase)) continue;
            string rn = r.Attr("name") is { Length: > 0 } x ? x : r.Id.Length > 0 ? r.Id : "radio";
            if (rn != name) continue;
            string v = r.Attr("value") ?? "on", u = v;
            for (int k = 2; !used.Add(u); k++) u = v + "_" + k;
            if (ReferenceEquals(r, n)) own = u;
            if (r.Attr("checked") != null) selected = u;
        }
        return (own, selected);
    }

    // ===================================================================== painting

    private void DrawCheck(PdfCanvas c, Rectangle r, bool radio, bool on, bool disabled)
    {
        float x = r.GetX(), y = r.GetY(), w = r.GetWidth(), h = r.GetHeight(), u = Px(1);
        var accent = disabled ? new DeviceRgb(0x9F, 0x9F, 0x9F) : ControlAccent;
        var line = disabled ? new DeviceRgb(0xC5, 0xC5, 0xC5) : ControlBorder;
        c.SaveState().SetLineWidth(u);
        if (radio)
        {
            float cx = x + w / 2, cy = y + h / 2, rad = Math.Min(w, h) / 2;
            c.SetFillColor(ColorConstants.WHITE).SetStrokeColor(on ? accent : line).Circle(cx, cy, rad - u / 2).FillStroke();
            if (on) c.SetFillColor(accent).Circle(cx, cy, rad * 0.54f).Fill();
        }
        else if (on)
        {
            c.SetFillColor(accent).RoundRectangle(x, y, w, h, Px(2)).Fill();
            c.SetStrokeColor(ColorConstants.WHITE).SetLineWidth(Px(2)).SetLineCapStyle(LineCapStyle.BUTT).SetLineJoinStyle(LineJoinStyle.MITER)
                .MoveTo(x + w * 0.22f, y + h * 0.52f).LineTo(x + w * 0.42f, y + h * 0.3f).LineTo(x + w * 0.78f, y + h * 0.72f).Stroke();
        }
        else
            c.SetFillColor(ColorConstants.WHITE).SetStrokeColor(line).RoundRectangle(x + u / 2, y + u / 2, w - u, h - u, Px(2)).FillStroke();
        c.RestoreState();
    }

    private void DrawBar(PdfCanvas c, Rectangle r, float frac, bool meter)
    {
        // Chrome: a bar half the box height, centred, with round ends
        float u = Px(1), x = r.GetX(), w = r.GetWidth(), h = Math.Max(2 * u, r.GetHeight() / 2), y = r.GetY() + (r.GetHeight() - h) / 2;
        float rad = h / 2;
        c.SaveState().SetLineWidth(u).SetFillColor(ControlFace).SetStrokeColor(ControlBorder)
            .RoundRectangle(x + u / 2, y + u / 2, w - u, h - u, rad).FillStroke();
        if (frac > 0)
            c.SetFillColor(meter ? MeterGood : ControlAccent).RoundRectangle(x + u, y + u, Math.Max(0, (w - 2 * u) * frac), h - 2 * u, Math.Max(0, rad - u)).Fill();
        c.RestoreState();
    }

    private void DrawRange(PdfCanvas c, Rectangle r, float frac)
    {
        float x = r.GetX(), w = r.GetWidth(), cy = r.GetY() + r.GetHeight() / 2, u = Px(1), knob = Px(8);
        float kx = x + knob + (w - 2 * knob) * frac;
        c.SaveState().SetFillColor(new DeviceRgb(0xEF, 0xEF, 0xEF)).SetStrokeColor(new DeviceRgb(0xB2, 0xB2, 0xB2)).SetLineWidth(u)
            .RoundRectangle(x + u, cy - Px(4), w - 2 * u, Px(8), Px(4)).FillStroke()
            .SetFillColor(ControlAccent).RoundRectangle(x + u, cy - Px(4), kx - x, Px(8), Px(4)).Fill()
            .Circle(kx, cy, knob).Fill().RestoreState();
    }

    private void DrawSelectArrow(PdfCanvas c, Rectangle r, ComputedStyle st, float avail)
    {
        float right = r.GetRight() - (BorderOf(st, "right")?.GetWidth() ?? 0) - (st.Length("padding-right", avail) ?? 0);
        float cx = right - Px(9), cy = r.GetY() + r.GetHeight() / 2, s = Px(3.5f);
        var color = st.Color("color") ?? ColorConstants.BLACK;
        c.SaveState().SetStrokeColor(color).SetLineWidth(Px(1.5f)).SetLineCapStyle(LineCapStyle.ROUND).SetLineJoinStyle(LineJoinStyle.ROUND)
            .MoveTo(cx - s, cy + s / 2).LineTo(cx, cy - s / 2).LineTo(cx + s, cy + s / 2).Stroke().RestoreState();
    }

    // ===================================================================== AcroForm fields

    private readonly Dictionary<PdfDocument, FormFields> _fieldsByDoc = new();

    private sealed class FormFields
    {
        public PdfAcroForm Form = null!;
        public readonly HashSet<string> Names = new(StringComparer.Ordinal);
        public readonly Dictionary<string, PdfFormField> Radios = new(StringComparer.Ordinal);
    }

    private FormFields FieldsOf(PdfDocument doc)
    {
        if (!_fieldsByDoc.TryGetValue(doc, out var f))
            _fieldsByDoc[doc] = f = new FormFields { Form = PdfAcroForm.GetAcroForm(doc, true)! };
        return f;
    }

    /// <summary>A field name not used yet in the document (HTML allows repeated names; PDF field names are unique).</summary>
    private static string Unique(FormFields f, string name)
    {
        string n = name;
        for (int i = 2; !f.Names.Add(n); i++) n = name + "_" + i;
        return n;
    }

    private static Rectangle Inset(Rectangle r, float d) =>
        new(r.GetX() + d, r.GetY() + d, Math.Max(0, r.GetWidth() - 2 * d), Math.Max(0, r.GetHeight() - 2 * d));

    private void AddCheckField(PlacedBox b, bool radio, string name, string value, bool on, string? groupValue, bool readOnly)
    {
        var f = FieldsOf(b.Pdf);
        if (!radio)
        {
            var cb = PdfFormField.CreateCheckBox(b.Pdf, b.OnPage, Unique(f, name), on);
            cb.SetBorderColor(ControlBorder);
            cb.SetBackgroundColor(ColorConstants.WHITE);
            if (readOnly) cb.SetReadOnly(true);
            f.Form.AddField(cb, b.Page);
            return;
        }
        if (!f.Radios.TryGetValue(name, out var group))
        {
            group = PdfFormField.CreateRadioGroup(b.Pdf, Unique(f, name), groupValue ?? "");
            f.Radios[name] = group;
            PdfFormField.CreateRadioButton(b.Pdf, b.OnPage, group, value);
            if (readOnly) group.SetReadOnly(true);
            f.Form.AddField(group, b.Page);
            return;
        }
        // further buttons of a group already in the form: add the widget to its page and build its appearances
        var btn = PdfFormField.CreateRadioButton(b.Pdf, b.OnPage, group, value);
        var w = btn.GetPdfObject();
        w.Put(PdfName.P, b.Page.GetPdfObject());
        var annots = b.Page.GetPdfObject().GetAsArray(PdfName.Annots);
        if (annots == null) { annots = new PdfArray(); b.Page.GetPdfObject().Put(PdfName.Annots, annots); }
        annots.Add(w);
        group.BuildButtonStates();
    }

    private void AddTextField(PlacedBox b, ComputedStyle st, float avail, string type, string name, string value, string[]? options,
        int listRows, bool multiline, bool readOnly, float fontSize, Color color, string? caption, bool multiple, string? maxLength, string? tip)
    {
        var f = FieldsOf(b.Pdf);
        // the widget covers the padding box; the page already shows the control's border and background
        float bl = BorderOf(st, "left")?.GetWidth() ?? 0;
        var rect = Inset(b.OnPage, bl);
        string fname = Unique(f, name);
        PdfFormField field;
        if (caption != null) field = PdfFormField.CreatePushButton(b.Pdf, rect, fname, caption);
        else if (options != null)
            field = listRows > 1 ? PdfFormField.CreateList(b.Pdf, rect, fname, value, options, multiple)
                                 : PdfFormField.CreateComboBox(b.Pdf, rect, fname, value, options);
        else
        {
            field = PdfFormField.CreateText(b.Pdf, rect, fname, value, multiline);
            if (type == "password") field.SetFieldFlag(PdfFormField.FF_PASSWORD);
            if (int.TryParse(maxLength, out var ml) && ml > 0) field.SetMaxLen(ml);
        }
        field.SetFontSize(fontSize);
        field.SetColor(color);
        // the page shows the control's border and background; the widget only its text
        field.SetBorderWidth(0); field.SetBorderColor(null); field.SetBackgroundColor(null);
        if (readOnly) field.SetReadOnly(true);
        if (!string.IsNullOrEmpty(tip)) field.SetToolTip(tip!);
        f.Form.AddField(field, b.Page);
    }

    // ===================================================================== replaced elements without printable content

    /// <summary>canvas, iframe, video, embed/object: a box of the element's size (300 x 150 px by default); a video shows
    /// its poster image, an embed/object with image (or SVG) data shows the image.</summary>
    private IElementLike? ReplacedBox(HtmlNode n, ComputedStyle st, float avail)
    {
        var src = n.Tag switch { "video" => n.Attr("poster"), "object" => n.Attr("data"), "embed" => n.Attr("src"), _ => null };
        if (src != null)
        {
            var proxy = new HtmlNode { Tag = "img", Parent = n.Parent };
            foreach (var kv in n.Attributes) proxy.Attributes[kv.Key] = kv.Value;
            proxy.Attributes["src"] = src;
            if (ImageOf(proxy, st, avail) is { } img)
            {
                if (n.Tag == "video" && HasCss(st, "width") && HasCss(st, "height"))
                {
                    // object-fit: contain inside the video box
                    var box = new Div().Add(img.SetAutoScale(true));
                    ApplyBox(box, st, avail);
                    return new IElementLike(new InlineBox(box));
                }
                return new IElementLike(img);
            }
            if (n.Tag is "object" or "embed") return null;
        }
        // pdfHTML has no box for these (no tag worker): nothing, like iText
        if (n.Tag is "object" or "embed" or "audio" || _props.PdfHtml) return null;
        var div = new Div();
        ApplyBox(div, st, avail);
        if (!HasCss(st, "width")) div.SetWidth(Px(300) + HSpace(st, avail));
        if (!HasCss(st, "height")) div.SetMinHeight(Px(150) + VSpace(st, avail));
        return new IElementLike(new InlineBox(div));
    }

    /// <summary>Either an image or an inline box.</summary>
    private sealed class IElementLike
    {
        public readonly Image? Image;
        public readonly InlineBox? Box;
        public IElementLike(Image img) { Image = img; }
        public IElementLike(InlineBox box) { Box = box; }
    }
}
