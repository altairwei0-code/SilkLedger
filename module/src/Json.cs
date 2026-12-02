using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SilkLedger;

/// <summary>
/// 极简 JSON 写入器。不引入外部依赖，避免和游戏自带 Newtonsoft 版本打架。
/// 用法：w.BeginObject(); w.Key("a").Str("x"); w.EndObject();
/// </summary>
public sealed class JsonWriter
{
    private readonly StringBuilder _sb = new();
    private readonly List<int> _counts = new();   // 每层已写元素数
    private bool _afterKey;

    public override string ToString() => _sb.ToString();

    private void Sep()
    {
        if (_afterKey) { _afterKey = false; return; }
        if (_counts.Count == 0) return;
        if (_counts[^1] > 0) _sb.Append(',');
        _counts[^1]++;
    }

    public JsonWriter BeginObject() { Sep(); _sb.Append('{'); _counts.Add(0); return this; }
    public JsonWriter EndObject() { _sb.Append('}'); _counts.RemoveAt(_counts.Count - 1); return this; }
    public JsonWriter BeginArray() { Sep(); _sb.Append('['); _counts.Add(0); return this; }
    public JsonWriter EndArray() { _sb.Append(']'); _counts.RemoveAt(_counts.Count - 1); return this; }

    public JsonWriter Key(string name)
    {
        Sep();
        Escape(name);
        _sb.Append(':');
        _afterKey = true;
        return this;
    }

    public JsonWriter Str(string? s)
    {
        Sep();
        if (s == null) _sb.Append("null"); else Escape(s);
        return this;
    }

    public JsonWriter Bool(bool b) { Sep(); _sb.Append(b ? "true" : "false"); return this; }
    public JsonWriter Num(int i) { Sep(); _sb.Append(i.ToString(CultureInfo.InvariantCulture)); return this; }
    public JsonWriter Num(long l) { Sep(); _sb.Append(l.ToString(CultureInfo.InvariantCulture)); return this; }

    public JsonWriter Num(float f)
    {
        Sep();
        if (float.IsNaN(f) || float.IsInfinity(f)) _sb.Append("null");
        else _sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
        return this;
    }

    public JsonWriter Num(double d)
    {
        Sep();
        if (double.IsNaN(d) || double.IsInfinity(d)) _sb.Append("null");
        else _sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        return this;
    }

    public JsonWriter Null() { Sep(); _sb.Append("null"); return this; }

    // 便捷方法
    public JsonWriter Prop(string k, string? v) => Key(k).Str(v);
    public JsonWriter Prop(string k, bool v) => Key(k).Bool(v);
    public JsonWriter Prop(string k, int v) => Key(k).Num(v);
    public JsonWriter Prop(string k, long v) => Key(k).Num(v);

    private void Escape(string s)
    {
        _sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': _sb.Append("\\\""); break;
                case '\\': _sb.Append("\\\\"); break;
                case '\n': _sb.Append("\\n"); break;
                case '\r': _sb.Append("\\r"); break;
                case '\t': _sb.Append("\\t"); break;
                case '\b': _sb.Append("\\b"); break;
                case '\f': _sb.Append("\\f"); break;
                default:
                    if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else _sb.Append(c);
                    break;
            }
        }
        _sb.Append('"');
    }
}
