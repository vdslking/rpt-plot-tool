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
                raw = EvalAst(df, ast);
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

                double aggVal = double.NaN;
                if (vCount > 0)
                {
                    if (fn == "median")
                    {
                        aggVal = QuickStats.MedianInPlace(valid.AsSpan(0, vCount));
                    }
                    else if (fn == "mean" || fn == "avg")
                    {
                        double s = 0.0;
                        for (int i = 0; i < vCount; i++) s += valid[i];
                        aggVal = s / vCount;
                    }
                    else if (fn == "sum")
                    {
                        double s = 0.0;
                        for (int i = 0; i < vCount; i++) s += valid[i];
                        aggVal = s;
                    }
                    else if (fn == "std")
                    {
                        if (vCount > 1)
                        {
                            double s = 0.0;
                            for (int i = 0; i < vCount; i++) s += valid[i];
                            double mean = s / vCount;
                            double sq = 0.0;
                            for (int i = 0; i < vCount; i++)
                            {
                                double d = valid[i] - mean;
                                sq += d * d;
                            }
                            aggVal = Math.Sqrt(sq / (vCount - 1));
                        }
                        else
                        {
                            aggVal = 0.0;
                        }
                    }
                }

                for (int i = 0; i < rows.Length; i++)
                {
                    result[rows[i]] = aggVal;
                }
            });

            return result;
        }

        private static double[] EvalAst(ColumnarDataFrame df, ExprNode node)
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
                    double[] child = EvalAst(df, node.Left!);
                    for (int i = 0; i < n; i++) child[i] = -child[i];
                    return child;
                }
                case ExprNodeType.BinaryOp:
                {
                    double[] l = EvalAst(df, node.Left!);
                    double[] r = EvalAst(df, node.Right!);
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
                    double[] arg = EvalAst(df, node.Left!);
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
                    double[] inner = EvalAst(df, node.Left!);
                    return BroadcastWaferAgg(df, inner, node.Text);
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
                            cols.Add(EvalAst(df, subAst));
                        }
                    }

                    double[] res = new double[n];
                    if (cols.Count == 0)
                    {
                        Array.Fill(res, double.NaN);
                        return res;
                    }

                    string fn = node.Text.ToLowerInvariant();
                    int kCols = cols.Count;
                    Parallel.For(0, n, i =>
                    {
                        Span<double> buf = stackalloc double[kCols];
                        int vc = 0;
                        for (int c = 0; c < kCols; c++)
                        {
                            double val = cols[c][i];
                            if (!double.IsNaN(val) && !double.IsInfinity(val))
                            {
                                buf[vc++] = val;
                            }
                        }

                        if (vc == 0)
                        {
                            res[i] = double.NaN;
                            return;
                        }

                        if (fn == "median")
                        {
                            res[i] = QuickStats.MedianInPlace(buf.Slice(0, vc));
                        }
                        else if (fn == "mean" || fn == "avg")
                        {
                            double s = 0.0;
                            for (int j = 0; j < vc; j++) s += buf[j];
                            res[i] = s / vc;
                        }
                        else if (fn == "sum")
                        {
                            double s = 0.0;
                            for (int j = 0; j < vc; j++) s += buf[j];
                            res[i] = s;
                        }
                        else if (fn == "std")
                        {
                            if (vc > 1)
                            {
                                double s = 0.0;
                                for (int j = 0; j < vc; j++) s += buf[j];
                                double m = s / vc;
                                double sq = 0.0;
                                for (int j = 0; j < vc; j++)
                                {
                                    double d = buf[j] - m;
                                    sq += d * d;
                                }
                                res[i] = Math.Sqrt(sq / (vc - 1));
                            }
                            else
                            {
                                res[i] = 0.0;
                            }
                        }
                    });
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

            if (_src[_pos] == '(')
            {
                _pos++;
                ExprNode inside = ParseAddSub();
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == ')') _pos++;
                return inside;
            }

            // Number check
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
                int argStart = _pos;
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if (c == '(') depth++;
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
            if (c == '+' || c == '-' || c == '*' || c == '/' || c == '^' || c == '(' || c == ')' || c == ',')
                return false;
            return true;
        }
    }
}
