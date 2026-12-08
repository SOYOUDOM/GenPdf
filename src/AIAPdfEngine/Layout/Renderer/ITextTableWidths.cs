using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Layout.Renderer;

/// <summary>
/// Column widths as iText's layout module computes them (<c>TableWidths</c>, iText 7/8), used for tables converted in
/// pdfHTML mode so that documents migrated from pdfHTML keep their layout. The automatic algorithm differs from the
/// browsers' one: percentages are honoured first, a column whose percentage is below its minimum width drops its
/// percentage and gets its minimum, and the remaining percentages share what is left.
/// </summary>
internal static class ITextTableWidths
{
    private const float Eps = 0.01f;          // MinMaxWidthUtils.getEps()
    private const float RendererEps = 1e-4f;  // AbstractRenderer.EPS

    private sealed class Col
    {
        public readonly float Min;
        public float Max, Width, Final = -1;
        public bool IsPercent, IsFixed;
        public Col(float min, float max)
        {
            Min = min > 0 ? min + Eps : 0;
            Max = max > 0 ? Math.Min(max + Eps, 32760) : 0;
        }
        public bool IsFlexible => !IsFixed && !IsPercent;
        public Col SetPoints(float w) { Width = Math.Max(Width, w); return this; }
        public Col ResetPoints(float w) { Width = w; IsPercent = false; return this; }
        public Col AddPoints(float w) { Width += w; return this; }
        public Col SetPercents(float p)
        {
            if (IsPercent) Width = Math.Max(Width, p);
            else { IsPercent = true; Width = p; }
            IsFixed = false;
            return this;
        }
        public Col AddPercents(float p) { Width += p; return this; }
    }

    private sealed class CellInfo
    {
        public Cell Cell = null!;
        public int Region, Row, Col, Colspan;
    }

    /// <param name="tableW">the table's own width minus the reserved border space (null = auto)</param>
    /// <param name="avail">the available width minus the reserved border space</param>
    public static float[] Resolve(Table t, Ctx c, float? tableW, float avail, bool separate, Dictionary<Cell, (float T, float R, float B, float L)> insets, out float minSum)
    {
        int n = t.NumColumns;
        bool fixedWidth = tableW != null;
        float tableWidth = tableW ?? avail;
        var cells = new List<CellInfo>();
        void Fill(List<Cell> list, int region)
        {
            foreach (var cell in list)
                if (!cell.Filler) cells.Add(new CellInfo { Cell = cell, Region = region, Row = cell.Row, Col = cell.Col, Colspan = Math.Min(t.EffectiveColspan[cell], n - cell.Col) });
        }
        Fill(t.Header, 1); Fill(t.Body, 2); Fill(t.Footer, 3);

        if (t.ITextFixedLayout && fixedWidth)
        {
            minSum = 0;
            return FixedLayout(t, c, cells, tableWidth, separate, insets);
        }

        // cells without colspan first, then top left to bottom right
        cells.Sort((a, b) =>
        {
            if ((a.Colspan == 1) ^ (b.Colspan == 1)) return a.Colspan - b.Colspan;
            if (a.Region == b.Region && a.Row == b.Row) return a.Col + a.Colspan - b.Col - b.Colspan;
            return a.Region == b.Region ? a.Row - b.Row : a.Region - b.Region;
        });

        // ---- calculateMinMaxWidths
        var mins = new float[n]; var maxs = new float[n];
        foreach (var ci in cells)
        {
            var (mi, ma) = CellMinMax(ci.Cell, c, insets);
            if (ci.Colspan == 1)
            {
                mins[ci.Col] = Math.Max(mi, mins[ci.Col]);
                maxs[ci.Col] = Math.Max(ma, maxs[ci.Col]);
            }
            else
            {
                float remainMin = mi, remainMax = ma;
                for (int i = ci.Col; i < ci.Col + ci.Colspan; i++) { remainMin -= mins[i]; remainMax -= maxs[i]; }
                if (remainMin > 0) for (int i = ci.Col; i < ci.Col + ci.Colspan; i++) mins[i] += remainMin / ci.Colspan;
                if (remainMax > 0) for (int i = ci.Col; i < ci.Col + ci.Colspan; i++) maxs[i] += remainMax / ci.Colspan;
            }
        }
        var w = new Col[n];
        for (int i = 0; i < n; i++) w[i] = new Col(mins[i], maxs[i]);
        minSum = 0;
        foreach (var col in w) minSum += col.Min;

        // ---- processCell
        foreach (var ci in cells)
        {
            var cw = CellWidth(ci.Cell, c, insets, separate, false);
            if (cw != null)
            {
                if (cw.IsPercentValue())
                {
                    if (ci.Colspan == 1) w[ci.Col].SetPercents(cw.GetValue());
                    else
                    {
                        int pointColumns = 0; float percentSum = 0;
                        for (int i = ci.Col; i < ci.Col + ci.Colspan; i++)
                            if (!w[i].IsPercent) pointColumns++; else percentSum += w[i].Width;
                        float addition = cw.GetValue() - percentSum;
                        if (addition > 0)
                        {
                            if (pointColumns == 0) for (int i = ci.Col; i < ci.Col + ci.Colspan; i++) w[i].AddPercents(addition / ci.Colspan);
                            else for (int i = ci.Col; i < ci.Col + ci.Colspan; i++) if (!w[i].IsPercent) w[i].SetPercents(addition / pointColumns);
                        }
                    }
                }
                else if (ci.Colspan == 1)
                {
                    var col = w[ci.Col];
                    if (!col.IsPercent)
                    {
                        if (col.Min <= cw.GetValue()) { col.SetPoints(cw.GetValue()); col.IsFixed = true; }
                        else col.SetPoints(col.Min);
                    }
                }
                else RemainWidth(w, ci, cw.GetValue());
            }
            else if (w[ci.Col].IsFlexible)
            {
                int flexible = 0; float remain = 0;
                for (int i = ci.Col; i < ci.Col + ci.Colspan; i++)
                    if (w[i].IsFlexible) { remain += w[i].Max - w[i].Width; flexible++; }
                if (remain > 0)
                    for (int i = ci.Col; i < ci.Col + ci.Colspan; i++)
                        if (w[i].IsFlexible) w[i].AddPoints(remain / flexible);
            }
        }

        // ---- processColumns (<col> widths)
        if (t.ITextColumnWidths is { } colWidths)
            for (int i = 0; i < n && i < colWidths.Length; i++)
            {
                var cw = colWidths[i];
                if (cw == null || cw.GetValue() <= 0) continue;
                if (cw.IsPercentValue())
                {
                    if (!w[i].IsPercent)
                    {
                        if (w[i].IsFixed && w[i].Width > w[i].Min) w[i].Max = w[i].Width;
                        w[i].SetPercents(cw.GetValue());
                    }
                }
                else if (!w[i].IsPercent && cw.GetValue() >= w[i].Min)
                {
                    if (w[i].IsFixed) w[i].SetPoints(cw.GetValue());
                    else { w[i].ResetPoints(cw.GetValue()); w[i].IsFixed = true; }
                }
            }

        Recalculate(w, ref tableWidth, fixedWidth, minSum);
        var res = new float[n];
        for (int i = 0; i < n; i++) res[i] = Math.Max(0, w[i].Final);
        return res;
    }

    /// <summary>Min/max width of a cell: its content plus padding and the border space it reserves.</summary>
    private static (float min, float max) CellMinMax(Cell cell, Ctx c, Dictionary<Cell, (float T, float R, float B, float L)> insets)
    {
        var cc = c.Child(cell);
        var bi = insets[cell];
        float pad = cc.OwnF(Property.PADDING_LEFT) + cc.OwnF(Property.PADDING_RIGHT) + bi.L + bi.R;
        float min = 0, max = 0;
        foreach (var ch in cell.Children)
        {
            var (mi, ma) = LayoutEngine.Intrinsic(ch, cc.Child(ch));
            min = Math.Max(min, mi); max = Math.Max(max, ma);
        }
        // CellRenderer.retrieveWidth returns null: a cell's own width does not count here (it is applied in processCell)
        return (Math.Max(0, min + pad), Math.Max(0, max + pad));
    }

    /// <summary>TableWidths.getCellWidth: a point width gets the padding and (half, when collapsed) borders added.</summary>
    private static UnitValue? CellWidth(Cell cell, Ctx c, Dictionary<Cell, (float T, float R, float B, float L)> insets, bool separate, bool zeroIsValid)
    {
        if (cell.CssWidth is not { } cw || cw.GetValue() < -RendererEps) return null;
        if (cw.GetValue() < RendererEps) return zeroIsValid ? UnitValue.CreatePointValue(0) : null;
        if (cw.IsPercentValue()) return cw;
        var cc = c.Child(cell);
        float bl = (cc.Own(Property.BORDER_LEFT) as Border)?.GetWidth() ?? 0, br = (cc.Own(Property.BORDER_RIGHT) as Border)?.GetWidth() ?? 0;
        float v = cw.GetValue() + (separate ? bl + br : (bl + br) / 2) + cc.OwnF(Property.PADDING_LEFT) + cc.OwnF(Property.PADDING_RIGHT);
        return UnitValue.CreatePointValue(v);
    }

    private static void RemainWidth(Col[] w, CellInfo ci, float cellWidth)
    {
        int flexibleCols = 0;
        float remain = cellWidth;
        for (int i = ci.Col; i < ci.Col + ci.Colspan; i++)
        {
            if (!w[i].IsPercent) { remain -= w[i].Width; if (!w[i].IsFixed) flexibleCols++; }
            else { remain = 0; break; }
        }
        if (remain <= 0) return;
        var flexibleIdx = Enumerable.Repeat(-1, ci.Colspan).ToArray();
        if (flexibleCols > 0)
        {
            for (int i = ci.Col; i < ci.Col + ci.Colspan; i++)
            {
                if (!w[i].IsFlexible) continue;
                if (w[i].Min > w[i].Width + remain / flexibleCols)
                {
                    w[i].ResetPoints(w[i].Min);
                    remain -= w[i].Min - w[i].Width;
                    flexibleCols--;
                    if (flexibleCols == 0 || remain <= 0) break;
                }
                else flexibleIdx[i - ci.Col] = i;
            }
            if (flexibleCols > 0 && remain > 0)
                foreach (var i in flexibleIdx)
                    if (i >= 0) { w[i].AddPoints(remain / flexibleCols); w[i].IsFixed = true; }
        }
        else for (int i = ci.Col; i < ci.Col + ci.Colspan; i++) w[i].AddPoints(remain / ci.Colspan);
    }

    private static void Recalculate(Col[] w, ref float tableWidth, bool fixedTableWidth, float minSum)
    {
        int n = w.Length;
        if (tableWidth - minSum < 0)
        {
            foreach (var col in w) col.Final = col.Min;
            return;
        }
        float sumOfPercents = 0, minTableWidth = 0, totalNonPercent = 0;
        foreach (var col in w)
        {
            if (col.IsPercent)
            {
                if (sumOfPercents < 100 && sumOfPercents + col.Width > 100) { col.Width = 100 - sumOfPercents; sumOfPercents += col.Width; }
                else if (sumOfPercents >= 100) { col.ResetPoints(col.Min); minTableWidth += col.Min; }
                else sumOfPercents += col.Width;
            }
            else { minTableWidth += col.Min; totalNonPercent += col.Width; }
        }

        bool toBalance = true;
        if (!fixedTableWidth)
        {
            float basedOnPercents = sumOfPercents < 100 ? totalNonPercent * 100 / (100 - sumOfPercents) : 0;
            foreach (var col in w)
                if (col.IsPercent && col.Width > 0) basedOnPercents = Math.Max(col.Max * 100 / col.Width, basedOnPercents);
            if (basedOnPercents <= tableWidth)
            {
                if (basedOnPercents >= minTableWidth) { tableWidth = basedOnPercents; toBalance = false; }
                else tableWidth = minTableWidth;
            }
        }

        if (sumOfPercents > 0 && sumOfPercents < 100 && totalNonPercent == 0)
        {
            // every column has a percentage but they add up to less than 100%: scale them up
            foreach (var col in w) col.Width = 100 * col.Width / sumOfPercents;
            sumOfPercents = 100;
        }

        if (!toBalance)
        {
            foreach (var col in w) col.Final = col.IsPercent ? tableWidth * col.Width / 100 : col.Width;
        }
        else if (sumOfPercents >= 100)
        {
            sumOfPercents = 100;
            bool recalc = false;
            float remain = tableWidth - minTableWidth;
            foreach (var col in w)
            {
                if (col.IsPercent)
                {
                    if (remain * col.Width / 100 >= col.Min) col.Final = remain * col.Width / 100;
                    else
                    {
                        col.Final = col.Min;
                        col.IsPercent = false;
                        remain -= col.Min;
                        sumOfPercents -= col.Width;
                        recalc = true;
                    }
                }
                else col.Final = col.Min;
            }
            if (recalc)
                foreach (var col in w)
                    if (col.IsPercent) col.Final = remain * col.Width / sumOfPercents;
        }
        else
        {
            float totalPercent = 0, minTotalNonPercent = 0, fixedAddition = 0, flexibleAddition = 0;
            bool hasFlexible = false;
            foreach (var col in w)
            {
                if (col.IsPercent)
                {
                    if (tableWidth * col.Width / 100 >= col.Min) { col.Final = tableWidth * col.Width / 100; totalPercent += col.Final; }
                    else
                    {
                        sumOfPercents -= col.Width;
                        col.ResetPoints(col.Min);
                        col.Final = col.Min;
                        minTotalNonPercent += col.Min;
                    }
                }
                else
                {
                    col.Final = col.Min;
                    minTotalNonPercent += col.Min;
                    float addition = col.Width - col.Min;
                    if (col.IsFixed) fixedAddition += addition;
                    else { flexibleAddition += addition; hasFlexible = true; }
                }
            }
            if (totalPercent + minTotalNonPercent > tableWidth)
            {
                // the percentages collide with the minimum widths
                float extra = tableWidth - minTotalNonPercent;
                if (sumOfPercents > 0)
                    foreach (var col in w)
                        if (col.IsPercent) col.Final = extra * col.Width / sumOfPercents;
            }
            else
            {
                float extra = tableWidth - totalPercent - minTotalNonPercent;
                if (fixedAddition > 0 && (extra < fixedAddition || !hasFlexible))
                {
                    foreach (var col in w)
                        if (col.IsFixed) col.Final += (col.Width - col.Min) * extra / fixedAddition;
                }
                else
                {
                    extra -= fixedAddition;
                    if (extra < flexibleAddition)
                    {
                        foreach (var col in w)
                        {
                            if (col.IsFixed) col.Final = col.Width;
                            else if (!col.IsPercent) col.Final += (col.Width - col.Min) * extra / flexibleAddition;
                        }
                    }
                    else
                    {
                        float totalFixed = 0, totalFlexible = 0, flexibleCount = 0;
                        foreach (var col in w)
                        {
                            if (col.IsFixed) { col.Final = col.Width; totalFixed += col.Width; }
                            else if (!col.IsPercent) { totalFlexible += col.Width; flexibleCount++; }
                        }
                        extra = tableWidth - totalPercent - totalFixed;
                        foreach (var col in w)
                            if (!col.IsPercent && !col.IsFixed)
                                col.Final = totalFlexible > 0 ? col.Width * extra / totalFlexible : flexibleCount > 0 ? extra / flexibleCount : 0;
                    }
                }
            }
        }
    }

    /// <summary>TableWidths.fixedLayout: &lt;col&gt; widths, else the first row's cells; the rest share what is left.</summary>
    private static float[] FixedLayout(Table t, Ctx c, List<CellInfo> cells, float tableWidth, bool separate, Dictionary<Cell, (float T, float R, float B, float L)> insets)
    {
        int n = t.NumColumns;
        var widths = new float[n];
        for (int i = 0; i < n; i++)
        {
            var cw = t.ITextColumnWidths != null && i < t.ITextColumnWidths.Length ? t.ITextColumnWidths[i] : null;
            widths[i] = cw == null || cw.GetValue() < 0 ? -1 : cw.IsPercentValue() ? cw.GetValue() * tableWidth / 100 : cw.GetValue();
        }
        int processed = 0;
        float remain = tableWidth;
        var ifPercent = Enumerable.Repeat(-1f, n).ToArray();
        float sumOfPercents = 0;
        int firstRegion = t.Header.Count > 0 ? 1 : 2;
        var firstRow = new Cell?[n];
        foreach (var ci in cells) if (ci.Region == firstRegion && ci.Row == 0 && ci.Col < n) firstRow[ci.Col] = ci.Cell;
        for (int i = 0; i < n; i++)
        {
            if (widths[i] == -1)
            {
                var cell = firstRow[i];
                if (cell == null) continue;
                var cw = CellWidth(cell, c, insets, separate, true);
                if (cw == null) continue;
                float width;
                if (cw.IsPercentValue()) { width = tableWidth * cw.GetValue() / 100; ifPercent[i] = cw.GetValue(); sumOfPercents += ifPercent[i]; }
                else width = cw.GetValue();
                int colspan = Math.Min(t.EffectiveColspan[cell], n - i);
                for (int j = 0; j < colspan; j++) widths[i + j] = width / colspan;
                remain -= widths[i];
                processed++;
            }
            else { remain -= widths[i]; processed++; }
        }
        if (remain > 0)
        {
            if (n == processed)
                for (int i = 0; i < n; i++) widths[i] = tableWidth * widths[i] / (tableWidth - remain);
        }
        else if (remain < 0)
        {
            for (int i = 0; i < n; i++) widths[i] += ifPercent[i] != -1 ? remain * ifPercent[i] / sumOfPercents : 0;
        }
        for (int i = 0; i < n; i++)
            if (widths[i] == -1) widths[i] = Math.Max(0, remain / (n - processed));
        return widths;
    }
}
