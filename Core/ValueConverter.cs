using System.Globalization;

namespace DbViewer.Core;

/// <summary>Converts user typed text into a CLR value that matches the column's declared type.</summary>
public static class ValueConverter
{
    public static bool TryParse(string text, string dataType, out object? value, out string? error)
    {
        value = text;
        error = null;
        var type = (dataType ?? string.Empty).ToLowerInvariant();

        if (type.Contains("bool") || type == "bit")
        {
            if (bool.TryParse(text.Trim(), out var b))
            {
                value = b;
                return true;
            }

            var trimmed = text.Trim();
            if (trimmed == "1" || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (trimmed == "0" || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            error = "需要 true/false 或 1/0";
            return false;
        }

        if (IsInteger(type))
        {
            if (long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            {
                value = l;
                return true;
            }

            error = "需要整数";
            return false;
        }

        if (type.Contains("real") || type.Contains("float") || type.Contains("double") || type.Contains("binary_float") || type.Contains("binary_double"))
        {
            if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            {
                value = d;
                return true;
            }

            error = "需要小数";
            return false;
        }

        if (type.Contains("decimal") || type.Contains("numeric") || type.Contains("money") || type.Contains("number"))
        {
            if (decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var m))
            {
                value = m;
                return true;
            }

            error = "需要数值";
            return false;
        }

        if (type.Contains("date") || type.Contains("time"))
        {
            if (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dt) ||
                DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                value = dt;
                return true;
            }

            error = "需要日期时间，例如 2024-05-01 13:20:00";
            return false;
        }

        if (type.Contains("uuid") || type.Contains("uniqueidentifier"))
        {
            if (Guid.TryParse(text.Trim(), out var g))
            {
                value = g;
                return true;
            }

            error = "需要 GUID";
            return false;
        }

        if (type.Contains("blob") || type.Contains("binary") || type.Contains("bytea") || type.Contains("image"))
        {
            var trimmed = text.Trim();
            try
            {
                if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    value = Convert.FromHexString(trimmed[2..]);
                    return true;
                }

                value = string.IsNullOrEmpty(trimmed) ? Array.Empty<byte>() : Convert.FromBase64String(trimmed);
                return true;
            }
            catch
            {
                error = "二进制内容需要 0x 十六进制或 Base64 文本";
                return false;
            }
        }

        return true;
    }

    public static bool IsInteger(string type)
    {
        if (type.Contains("interval") || type.Contains("point"))
        {
            return false;
        }

        return type.Contains("int") || type is "serial" or "bigserial" or "smallserial" or "number";
    }
}
