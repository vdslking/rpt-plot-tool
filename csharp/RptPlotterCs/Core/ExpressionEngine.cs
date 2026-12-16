using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace RptPlotterCs.Core
{
    public enum ExprNodeType
    {
        Constant,
        Column,
        UnaryMinus,
        BinaryOp,
        ScalarFunc,
        WaferAggFunc,
        MultiColAggFunc
    }

    public sealed class ExprNode
    {
        public ExprNodeType NodeType;
        public double ConstValue;
        public string Text = "";
        public char Op;
        public ExprNode? Left;
        public ExprNode? Right;
        public List<string> ColArgs = new List<string>();
    }

    public static class ExpressionEngine
    {
        /// <summary>
        /// Splits a comma-separated expression list at the top level only,
        /// ignoring commas inside (), [], {}, single/double quotes, and backticks.
        /// Exact port of Python core_fixes.split_top_level().
        /// </summary>
        public static List<string> SplitTopLevel(string? text)
        {
            var parts = new List<string>();
            string src = (text ?? "").Trim();
            if (string.IsNullOrEmpty(src)) return parts;

            int start = 0;
            var stack = new Stack<char>();
            char quote = '\0';
            bool escaped = false;

            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                if (quote != '\0')
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (c == '\\')
                    {
                        escaped = true;
                    }
                    else if (c == quote)
                    {
                        quote = '\0';
                    }
                    continue;
                }

                if (c == '\'' || c == '"' || c == '`')
                {
                    quote = c;
                }
                else if (c == '(' || c == '[' || c == '{')
                {
                    stack.Push(c);
                }
                else if (c == ')' || c == ']' || c == '}')
                {
                    char expected = c == ')' ? '(' : (c == ']' ? '[' : '{');
                    if (stack.Count == 0 || stack.Pop() != expected)
                        throw new FormatException($"公式括號不匹配：{src}");
                }
                else if (c == ',' && stack.Count == 0)
                {
                    string part = src.Substring(start, i - start).Trim();
                    if (string.IsNullOrEmpty(part))
                        throw new FormatException($"公式有空白項目：{src}");
                    parts.Add(part);
                    start = i + 1;
                }
            }

            if (quote != '\0' || stack.Count > 0)
                throw new FormatException($"公式括號或引號未結束：{src}");

            string last = src.Substring(start).Trim();
            if (string.IsNullOrEmpty(last))
                throw new FormatException($"公式尾端有空白項目：{src}");
            parts.Add(last);
            return parts;
        }

        public static double[] EvaluateExpression(
            ColumnarDataFrame df,
            string expression,
            double factor = 1.0,
            bool useWaferMedian = false)
        {
            int n = df.RowCount;
            if (n == 0) return Array.Empty<double>();

            string expr = (expression ?? "").Trim();
            if (string.IsNullOrEmpty(expr))
            {
                double[] nanArr = new double[n];
                Array.Fill(nanArr, double.NaN);
                return nanArr;
            }

            double[] raw;
            if (df.HasDoubleColumn(expr))
            {
                double[] col = df.GetDoubleColumn(expr);
                raw = new double[n];
                Array.Copy(col, raw, n);
            }
            else
            {
                ExprNode ast = FormulaParser.Parse(expr);
                raw = EvalAst(df, ast, useWaferBucketsForAgg: true);
            }

            if (factor != 1.0)
            {
                for (int i = 0; i < n; i++)
                {
                    raw[i] *= factor;
                }
            }

            if (useWaferMedian)
            {
                raw = BroadcastWaferAgg(df, raw, "median");
            }

            return raw;
        }

        /// <summary>
        /// Evaluates an expression over a subset of rows (e.g. one group in Summary table)
        /// where outer aggregations pool across the entire group (matching Python group_cols=None).
        /// </summary>
        public static double EvaluateSummaryMedian(ColumnarDataFrame df, string expression, int[] groupRows, double factor = 1.0)
        {
            if (groupRows.Length == 0 || df.RowCount == 0) return double.NaN;
            string expr = (expression ?? "").Trim();
            if (string.IsNullOrEmpty(expr)) return double.NaN;

            // Build lightweight slice for the group
            bool[] mask = new bool[df.RowCount];
            for (int i = 0; i < groupRows.Length; i++) mask[groupRows[i]] = true;
            ColumnarDataFrame sub = df.FilterRows(mask);
            if (sub.RowCount == 0) return double.NaN;

            List<string> parts = SplitTopLevel(expr);
            List<double> allVals = new List<double>(sub.RowCount * Math.Max(1, parts.Count));
            foreach (string part in parts)
            {
                double[] arr;
                if (sub.HasDoubleColumn(part))
                {
                    arr = sub.GetDoubleColumn(part);
                }
                else
                {
                    ExprNode ast = FormulaParser.Parse(part);
                    arr = EvalAst(sub, ast, useWaferBucketsForAgg: false);
                }
                for (int i = 0; i < arr.Length; i++)
                {
                    double v = arr[i] * factor;
                    if (!double.IsNaN(v) && !double.IsInfinity(v))
                        allVals.Add(v);
                }
            }
            if (allVals.Count == 0) return double.NaN;
            double[] valid = allVals.ToArray();
            return QuickStats.MedianInPlace(valid.AsSpan());
        }

        /// <summary>
        /// Evaluates potentially multi-pair comma-separated X and Y expressions
        /// (e.g., x_col="A,mean(A)", y_col="B,mean(B)" or BJT Gummel curves),
        /// concatenating all pairs into a single scatter DataFrame with x_plot, y_plot,
        /// xy_src, _src_key, plus metadata &amp; MAP coordinates.
        /// Matches Python scatter.py:_compute_scatter_data_cached().
        /// </summary>
        public static ColumnarDataFrame EvaluateMultiPairScatter(
            ColumnarDataFrame df,
            string xColRaw,
            string yColRaw,
            double xFactor = 1.0,
            double yFactor = 1.0)
        {
            List<string> xExprs = SplitTopLevel(xColRaw);
            List<string> yExprs = SplitTopLevel(yColRaw);
            if (xExprs.Count == 0 || yExprs.Count == 0)
                throw new ArgumentException("x_col / y_col 不可為空白");
            if (xExprs.Count != yExprs.Count)
                throw new ArgumentException($"X/Y 公式數量不同：X={xExprs.Count}，Y={yExprs.Count}");

            int pairCount = xExprs.Count;
            int srcRows = df.RowCount;
            if (srcRows == 0) return new ColumnarDataFrame(0);

            string[] metaStrCols = { "GroupName", "Lot", "corr_lot", "Wafer", "lot_wafer", "Site" };
            string[] mapDblCols = { "SHOT_X", "SHOT_Y", "X_step", "Y_step", "offset_X", "offset_Y", "x_coord", "y_coord", "Radius (mm)" };

            var keptMetaStr = new List<string>();
            foreach (string c in metaStrCols) if (df.HasStringColumn(c)) keptMetaStr.Add(c);
            var keptMapDbl = new List<string>();
            foreach (string c in mapDblCols) if (df.HasDoubleColumn(c)) keptMapDbl.Add(c);

            // Evaluate each pair and collect finite rows
            var pairXs = new double[pairCount][];
            var pairYs = new double[pairCount][];
            var pairSrcLabels = new string[pairCount];
            int totalValid = 0;

            for (int p = 0; p < pairCount; p++)
            {
                pairXs[p] = EvaluateExpression(df, xExprs[p], xFactor, useWaferMedian: false);
                pairYs[p] = EvaluateExpression(df, yExprs[p], yFactor, useWaferMedian: false);
                pairSrcLabels[p] = $"{xExprs[p]}/{yExprs[p]}";
                for (int r = 0; r < srcRows; r++)
                {
                    double xv = pairXs[p][r];
                    double yv = pairYs[p][r];
                    if (!double.IsNaN(xv) && !double.IsInfinity(xv) &&
                        !double.IsNaN(yv) && !double.IsInfinity(yv))
                    {
                        totalValid++;
                    }
                }
            }

            ColumnarDataFrame output = new ColumnarDataFrame(totalValid);
            double[] outX = new double[totalValid];
            double[] outY = new double[totalValid];
            string[] outXySrc = new string[totalValid];
            string[] outSrcKey = new string[totalValid];

            var outStrDict = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (string c in keptMetaStr) outStrDict[c] = new string[totalValid];
            var outDblDict = new Dictionary<string, double[]>(StringComparer.Ordinal);
            foreach (string c in keptMapDbl) outDblDict[c] = new double[totalValid];

            int dstIdx = 0;
            for (int p = 0; p < pairCount; p++)
            {
                double[] xs = pairXs[p];
                double[] ys = pairYs[p];
                string xySrc = pairSrcLabels[p];
                for (int r = 0; r < srcRows; r++)
                {
                    double xv = xs[r];
                    double yv = ys[r];
                    if (double.IsNaN(xv) || double.IsInfinity(xv) ||
                        double.IsNaN(yv) || double.IsInfinity(yv))
                        continue;

                    outX[dstIdx] = xv;
                    outY[dstIdx] = yv;
                    outXySrc[dstIdx] = xySrc;
                    outSrcKey[dstIdx] = $"{r}|{xySrc}";

                    foreach (string c in keptMetaStr)
                        outStrDict[c][dstIdx] = df.GetStringColumn(c)[r];
                    foreach (string c in keptMapDbl)
                        outDblDict[c][dstIdx] = df.GetDoubleColumn(c)[r];

                    dstIdx++;
                }
            }

            foreach (var kv in outStrDict) output.SetStringColumn(kv.Key, kv.Value);
            foreach (var kv in outDblDict) output.SetDoubleColumn(kv.Key, kv.Value);
            output.SetStringColumn("xy_src", outXySrc);
            output.SetStringColumn("_src_key", outSrcKey);
            output.SetDoubleColumn("x_plot", outX);
            output.SetDoubleColumn("y_plot", outY);

            return output;
        }

        public static double[] BroadcastWaferAgg(ColumnarDataFrame df, double[] sourceValues, string funcName)
        {
            int n = df.RowCount;
            double[] result = new double[n];
            int[][] buckets = df.GetOrBuildWaferBucketIndex();
            string fn = funcName.ToLowerInvariant();

            Parallel.For(0, buckets.Length, b =>
            {
                int[] rows = buckets[b];
                double[] valid = new double[rows.Length];
                int vCount = 0;
                for (int i = 0; i < rows.Length; i++)
                {
                    double val = sourceValues[rows[i]];
                    if (!double.IsNaN(val) && !double.IsInfinity(val))
                    {
                        valid[vCount++] = val;
                    }
                }

                double aggVal = ComputeAggregate(valid.AsSpan(0, vCount), fn);

                // FIX-05: Keep all-empty (NaN/Inf) source rows as NaN instead of filling them
                for (int i = 0; i < rows.Length; i++)
                {
                    int r = rows[i];
                    double orig = sourceValues[r];
                    result[r] = (!double.IsNaN(orig) && !double.IsInfinity(orig)) ? aggVal : double.NaN;
                }
            });

            return result;
        }

        private static double ComputeAggregate(Span<double> valid, string fn)
        {
            int vCount = valid.Length;
            if (vCount == 0) return double.NaN;
            if (fn == "median")
            {
                return QuickStats.MedianInPlace(valid);
            }
            if (fn == "mean" || fn == "avg")
            {
                double s = 0.0;
                for (int i = 0; i < vCount; i++) s += valid[i];
                return s / vCount;
            }
            if (fn == "sum")
            {
                double s = 0.0;
                for (int i = 0; i < vCount; i++) s += valid[i];
                return s;
            }
            if (fn == "std")
            {
                if (vCount <= 1) return double.NaN;
                double s = 0.0;
                for (int i = 0; i < vCount; i++) s += valid[i];
                double mean = s / vCount;
                double sq = 0.0;
                for (int i = 0; i < vCount; i++)
                {
                    double d = valid[i] - mean;
                    sq += d * d;
                }
                return Math.Sqrt(sq / (vCount - 1));
            }
            return double.NaN;
        }

        private static double[] EvalAst(ColumnarDataFrame df, ExprNode node, bool useWaferBucketsForAgg)
        {
            int n = df.RowCount;
            switch (node.NodeType)
            {
                case ExprNodeType.Constant:
                {
                    double[] res = new double[n];
                    Array.Fill(res, node.ConstValue);
                    return res;
                }
                case ExprNodeType.Column:
                {
                    if (df.HasDoubleColumn(node.Text))
                    {
                        double[] src = df.GetDoubleColumn(node.Text);
                        double[] res = new double[n];
                        Array.Copy(src, res, n);
                        return res;
                    }
                    // Case-insensitive fallback
                    foreach (string colName in df.DoubleColumnNames)
                    {
                        if (string.Equals(colName, node.Text, StringComparison.OrdinalIgnoreCase))
                        {
                            double[] src = df.GetDoubleColumn(colName);
                            double[] res = new double[n];
                            Array.Copy(src, res, n);
                            return res;
                        }
                    }
                    double[] nanRes = new double[n];
                    Array.Fill(nanRes, double.NaN);
                    return nanRes;
                }
                case ExprNodeType.UnaryMinus:
                {
                    double[] child = EvalAst(df, node.Left!, useWaferBucketsForAgg);
                    for (int i = 0; i < n; i++) child[i] = -child[i];
                    return child;
                }
                case ExprNodeType.BinaryOp:
                {
                    double[] l = EvalAst(df, node.Left!, useWaferBucketsForAgg);
                    double[] r = EvalAst(df, node.Right!, useWaferBucketsForAgg);
                    char op = node.Op;
                    for (int i = 0; i < n; i++)
                    {
                        double a = l[i];
                        double b = r[i];
                        if (double.IsNaN(a) || double.IsNaN(b))
                        {
                            l[i] = double.NaN;
                            continue;
                        }
                        switch (op)
                        {
                            case '+': l[i] = a + b; break;
                            case '-': l[i] = a - b; break;
                            case '*': l[i] = a * b; break;
                            case '/': l[i] = (b == 0.0) ? double.NaN : (a / b); break;
                            case '^': l[i] = Math.Pow(a, b); break;
                        }
                    }
                    return l;
                }
                case ExprNodeType.ScalarFunc:
                {
                    double[] arg = EvalAst(df, node.Left!, useWaferBucketsForAgg);
                    string fn = node.Text.ToLowerInvariant();
                    for (int i = 0; i < n; i++)
                    {
                        double v = arg[i];
                        if (double.IsNaN(v)) continue;
                        switch (fn)
                        {
                            case "abs": arg[i] = Math.Abs(v); break;
                            case "log10": arg[i] = v > 0.0 ? Math.Log10(v) : double.NaN; break;
                            case "log":
                            case "ln": arg[i] = v > 0.0 ? Math.Log(v) : double.NaN; break;
                            case "sqrt": arg[i] = v >= 0.0 ? Math.Sqrt(v) : double.NaN; break;
                            case "exp": arg[i] = Math.Exp(v); break;
                        }
                    }
                    return arg;
                }
                case ExprNodeType.WaferAggFunc:
                {
                    double[] inner = EvalAst(df, node.Left!, useWaferBucketsForAgg);
                    if (useWaferBucketsForAgg)
                    {
                        return BroadcastWaferAgg(df, inner, node.Text);
                    }
                    // Overall aggregation across all rows in df (for Summary table group_cols=None)
                    double[] valid = new double[n];
                    int vc = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (!double.IsNaN(inner[i]) && !double.IsInfinity(inner[i]))
                            valid[vc++] = inner[i];
                    }
                    double agg = ComputeAggregate(valid.AsSpan(0, vc), node.Text.ToLowerInvariant());
                    double[] res = new double[n];
                    for (int i = 0; i < n; i++)
                        res[i] = (!double.IsNaN(inner[i]) && !double.IsInfinity(inner[i])) ? agg : double.NaN;
                    return res;
                }
                case ExprNodeType.MultiColAggFunc:
                {
                    List<double[]> cols = new List<double[]>();
                    foreach (string cName in node.ColArgs)
                    {
                        if (df.HasDoubleColumn(cName))
                        {
                            cols.Add(df.GetDoubleColumn(cName));
                        }
                        else
                        {
                            ExprNode subAst = FormulaParser.Parse(cName);
                            cols.Add(EvalAst(df, subAst, useWaferBucketsForAgg));
                        }
                    }

                    double[] res = new double[n];
                    if (cols.Count == 0)
                    {
                        Array.Fill(res, double.NaN);
                        return res;
                    }

                    // Match Python core_fixes.eval_with_agg:
                    // Pool all argument series within each (GroupName, Lot, Wafer) bucket (or overall if !useWaferBucketsForAgg),
                    // and mask rows where ALL argument series are NaN (FIX-05).
                    string fn = node.Text.ToLowerInvariant();
                    int kCols = cols.Count;

                    bool[] anyValidRow = new bool[n];
                    for (int r = 0; r < n; r++)
                    {
                        for (int c = 0; c < kCols; c++)
                        {
                            double v = cols[c][r];
                            if (!double.IsNaN(v) && !double.IsInfinity(v))
                            {
                                anyValidRow[r] = true;
                                break;
                            }
                        }
                    }

                    if (useWaferBucketsForAgg)
                    {
                        int[][] buckets = df.GetOrBuildWaferBucketIndex();
                        Parallel.For(0, buckets.Length, b =>
                        {
                            int[] rows = buckets[b];
                            double[] pool = new double[rows.Length * kCols];
                            int vc = 0;
                            for (int c = 0; c < kCols; c++)
                            {
                                double[] colArr = cols[c];
                                for (int i = 0; i < rows.Length; i++)
                                {
                                    double v = colArr[rows[i]];
                                    if (!double.IsNaN(v) && !double.IsInfinity(v))
                                        pool[vc++] = v;
                                }
                            }
                            double agg = ComputeAggregate(pool.AsSpan(0, vc), fn);
                            for (int i = 0; i < rows.Length; i++)
                            {
                                int r = rows[i];
                                res[r] = anyValidRow[r] ? agg : double.NaN;
                            }
                        });
                    }
                    else
                    {
                        double[] pool = new double[n * kCols];
                        int vc = 0;
                        for (int c = 0; c < kCols; c++)
                        {
                            double[] colArr = cols[c];
                            for (int r = 0; r < n; r++)
                            {
                                double v = colArr[r];
                                if (!double.IsNaN(v) && !double.IsInfinity(v))
                                    pool[vc++] = v;
                            }
                        }
                        double agg = ComputeAggregate(pool.AsSpan(0, vc), fn);
                        for (int r = 0; r < n; r++)
                            res[r] = anyValidRow[r] ? agg : double.NaN;
                    }
                    return res;
                }
                default:
                    return new double[n];
            }
        }
    }

    internal sealed class FormulaParser
    {
        private readonly string _src;
        private int _pos;

        private FormulaParser(string src)
        {
            _src = src.Replace("**", "^");
            _pos = 0;
        }

        public static ExprNode Parse(string formula)
        {
            FormulaParser p = new FormulaParser(formula);
            ExprNode node = p.ParseAddSub();
            return node;
        }

        private void SkipWs()
        {
            while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++;
        }

        private ExprNode ParseAddSub()
        {
            ExprNode left = ParseMulDiv();
            while (true)
            {
                SkipWs();
                if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-'))
                {
                    char op = _src[_pos++];
                    ExprNode right = ParseMulDiv();
                    left = new ExprNode
                    {
                        NodeType = ExprNodeType.BinaryOp,
                        Op = op,
                        Left = left,
                        Right = right
                    };
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private ExprNode ParseMulDiv()
        {
            ExprNode left = ParsePower();
            while (true)
            {
                SkipWs();
                if (_pos < _src.Length && (_src[_pos] == '*' || _src[_pos] == '/'))
                {
                    char op = _src[_pos++];
                    ExprNode right = ParsePower();
                    left = new ExprNode
                    {
                        NodeType = ExprNodeType.BinaryOp,
                        Op = op,
                        Left = left,
                        Right = right
                    };
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private ExprNode ParsePower()
        {
            ExprNode left = ParseUnary();
            SkipWs();
            if (_pos < _src.Length && _src[_pos] == '^')
            {
                _pos++;
                ExprNode right = ParsePower();
                return new ExprNode
                {
                    NodeType = ExprNodeType.BinaryOp,
                    Op = '^',
                    Left = left,
                    Right = right
                };
            }
            return left;
        }

        private ExprNode ParseUnary()
        {
            SkipWs();
            if (_pos < _src.Length && _src[_pos] == '+')
            {
                _pos++;
                return ParseUnary();
            }
            if (_pos < _src.Length && _src[_pos] == '-')
            {
                _pos++;
                return new ExprNode
                {
                    NodeType = ExprNodeType.UnaryMinus,
                    Left = ParseUnary()
                };
            }
            return ParsePrimary();
        }

        private ExprNode ParsePrimary()
        {
            SkipWs();
            if (_pos >= _src.Length)
            {
                return new ExprNode { NodeType = ExprNodeType.Constant, ConstValue = double.NaN };
            }

            // Backtick-quoted column name (e.g. `欄位 含空白`) — FIX-03
            if (_src[_pos] == '`')
            {
                _pos++; // consume opening '`'
                int start = _pos;
                while (_pos < _src.Length && _src[_pos] != '`')
                {
                    _pos++;
                }
                string colName = _src.Substring(start, _pos - start);
                if (_pos < _src.Length && _src[_pos] == '`') _pos++; // consume closing '`'
                return new ExprNode { NodeType = ExprNodeType.Column, Text = colName };
            }

            if (_src[_pos] == '(')
            {
                _pos++;
                ExprNode inside = ParseAddSub();
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == ')') _pos++;
                return inside;
            }

            // Number check (with scientific notation e.g. 1e-6, 6.49E+12)
            if (char.IsDigit(_src[_pos]) || _src[_pos] == '.')
            {
                int start = _pos;
                while (_pos < _src.Length && (char.IsDigit(_src[_pos]) || _src[_pos] == '.'))
                {
                    _pos++;
                }
                if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                {
                    int expStart = _pos;
                    _pos++;
                    if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                    if (_pos < _src.Length && char.IsDigit(_src[_pos]))
                    {
                        while (_pos < _src.Length && char.IsDigit(_src[_pos])) _pos++;
                    }
                    else
                    {
                        _pos = expStart;
                    }
                }

                // Make sure this isn't a column name starting with a digit (e.g., 1_VTS)
                if (_pos < _src.Length && (char.IsLetter(_src[_pos]) || _src[_pos] == '_'))
                {
                    while (_pos < _src.Length && IsIdentifierChar(_src[_pos])) _pos++;
                    string colToken = _src.Substring(start, _pos - start).Trim();
                    return new ExprNode { NodeType = ExprNodeType.Column, Text = colToken };
                }

                string numStr = _src.Substring(start, _pos - start);
                if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal))
                {
                    return new ExprNode { NodeType = ExprNodeType.Constant, ConstValue = dVal };
                }
            }

            // Identifier or Function Call
            int idStart = _pos;
            while (_pos < _src.Length && IsIdentifierChar(_src[_pos]))
            {
                _pos++;
            }
            string ident = _src.Substring(idStart, _pos - idStart).Trim();
            SkipWs();

            if (_pos < _src.Length && _src[_pos] == '(')
            {
                _pos++; // consume '('
                List<string> rawArgs = new List<string>();
                int depth = 0;
                char quote = '\0';
                int argStart = _pos;
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if (quote != '\0')
                    {
                        if (c == quote) quote = '\0';
                        _pos++;
                        continue;
                    }
                    if (c == '`' || c == '\'' || c == '"')
                    {
                        quote = c;
                    }
                    else if (c == '(') depth++;
                    else if (c == ')')
                    {
                        if (depth == 0)
                        {
                            string lastArg = _src.Substring(argStart, _pos - argStart).Trim();
                            if (!string.IsNullOrEmpty(lastArg)) rawArgs.Add(lastArg);
                            _pos++; // consume ')'
                            break;
                        }
                        depth--;
                    }
                    else if (c == ',' && depth == 0)
                    {
                        rawArgs.Add(_src.Substring(argStart, _pos - argStart).Trim());
                        argStart = _pos + 1;
                    }
                    _pos++;
                }

                string fnLower = ident.ToLowerInvariant();
                if (fnLower == "median" || fnLower == "mean" || fnLower == "avg" || fnLower == "sum" || fnLower == "std")
                {
                    if (rawArgs.Count <= 1)
                    {
                        ExprNode inner = rawArgs.Count == 1
                            ? Parse(rawArgs[0])
                            : new ExprNode { NodeType = ExprNodeType.Constant, ConstValue = double.NaN };
                        return new ExprNode
                        {
                            NodeType = ExprNodeType.WaferAggFunc,
                            Text = fnLower,
                            Left = inner
                        };
                    }
                    else
                    {
                        return new ExprNode
                        {
                            NodeType = ExprNodeType.MultiColAggFunc,
                            Text = fnLower,
                            ColArgs = rawArgs
                        };
                    }
                }
                else
                {
                    ExprNode inner = rawArgs.Count >= 1
                        ? Parse(rawArgs[0])
                        : new ExprNode { NodeType = ExprNodeType.Constant, ConstValue = double.NaN };
                    return new ExprNode
                    {
                        NodeType = ExprNodeType.ScalarFunc,
                        Text = fnLower,
                        Left = inner
                    };
                }
            }

            if (string.IsNullOrEmpty(ident) && _pos < _src.Length)
            {
                _pos++;
            }

            return new ExprNode
            {
                NodeType = ExprNodeType.Column,
                Text = ident
            };
        }

        private static bool IsIdentifierChar(char c)
        {
            if (char.IsWhiteSpace(c)) return false;
            if (c == '+' || c == '-' || c == '*' || c == '/' || c == '^' || c == '(' || c == ')' || c == ',' || c == '`')
                return false;
            return true;
        }
    }
}
