#if UNITY_5_3_OR_NEWER
using System;
using System.Globalization;
using System.Numerics;
using System.Xml;

namespace Protobot.Collaboration {
    // Keep DataContract's JSON mapping and decode numeric values with the same
    // nearest-even rounding as the helper. Mono can be one ULP off, which changes document hashes.
    internal sealed class WireNumberReader : XmlDictionaryReader {
        private readonly XmlDictionaryReader reader;
        public WireNumberReader(XmlDictionaryReader reader) { this.reader = reader; }

        private static double ReadDouble(string value) => IsNonfinite(value) ? XmlConvert.ToDouble(value) :
            BitConverter.Int64BitsToDouble(ReadBits(value, 52, 1023, long.MinValue));
        private static float ReadFloat(string value) => IsNonfinite(value) ? XmlConvert.ToSingle(value) :
            BitConverter.Int32BitsToSingle(unchecked((int)ReadBits(value, 23, 127, 1L << 31)));
        private static bool IsNonfinite(string value) => value == "NaN" || value == "INF" || value == "-INF";

        private static long ReadBits(string value, int fractionBits, int bias, long signBit) {
            bool negative = value.Length > 0 && value[0] == '-';
            int start = negative ? 1 : 0;
            if (value.Length <= 15 && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer) &&
                (fractionBits == 52 || Math.Abs(integer) <= (1 << 24))) {
                if (integer == 0) return negative ? signBit : 0;
                return fractionBits == 52 ? BitConverter.DoubleToInt64Bits(integer) : (uint)BitConverter.SingleToInt32Bits(integer);
            }

            // A finite IEEE floating-point value emitted by the helper takes at
            // most 24 characters. Bound arithmetic for larger incoming literals.
            if (value.Length > 1024) throw new FormatException("Floating-point token is too long.");
            int exponentStart = value.IndexOf('E');
            if (exponentStart < 0) exponentStart = value.IndexOf('e');
            int end = exponentStart < 0 ? value.Length : exponentStart;
            int exponent = 0;
            if (exponentStart >= 0 && !int.TryParse(value.Substring(exponentStart + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                throw new FormatException("Invalid floating-point exponent.");

            BigInteger significand = BigInteger.Zero;
            int point = -1, digits = 0;
            for (int i = start; i < end; i++) {
                char digit = value[i];
                if (digit == '.' && point < 0) { point = i; continue; }
                if (digit < '0' || digit > '9') throw new FormatException("Invalid floating-point value.");
                significand = significand * 10 + (digit - '0');
                digits++;
            }
            if (digits == 0) throw new FormatException("Missing floating-point value.");
            long sign = negative ? signBit : 0;
            if (significand.IsZero || exponent < -2048) return sign;
            long infinity = sign | ((2L * bias + 1) << fractionBits);
            if (exponent > 2048) return infinity;
            int decimalPower = exponent - (point < 0 ? 0 : end - point - 1);
            var numerator = significand * BigInteger.Pow(10, Math.Max(decimalPower, 0));
            var denominator = BigInteger.Pow(10, Math.Max(-decimalPower, 0));

            int binaryPower = BitLength(numerator) - BitLength(denominator);
            if (binaryPower < 0 ? (numerator << -binaryPower) < denominator : numerator < (denominator << binaryPower)) binaryPower--;
            if (binaryPower > bias) return infinity;
            int minNormalPower = 1 - bias;
            int unit = Math.Max(binaryPower, minNormalPower) - fractionBits;
            if (unit < 0) numerator <<= -unit;
            else denominator <<= unit;

            var mantissa = BigInteger.DivRem(numerator, denominator, out var remainder);
            int half = (remainder << 1).CompareTo(denominator);
            if (half > 0 || half == 0 && !mantissa.IsEven) mantissa++;
            // For normals, the implicit leading bit advances the biased exponent by one.
            // The same addition handles a mantissa that rounds up to the next exponent.
            long bits = (long)mantissa;
            if (binaryPower >= minNormalPower) bits += (long)(binaryPower + bias - 1) << fractionBits;
            return sign | bits;
        }

        private static int BitLength(BigInteger value) {
            var bytes = value.ToByteArray();
            int bits = 8 * (bytes.Length - 1);
            for (int leading = bytes[bytes.Length - 1]; leading > 0; leading >>= 1) bits++;
            return bits;
        }

        public override double ReadContentAsDouble() => ReadDouble(reader.ReadContentAsString());
        public override double ReadElementContentAsDouble() => ReadDouble(reader.ReadElementContentAsString());
        public override float ReadContentAsFloat() => ReadFloat(reader.ReadContentAsString());
        public override float ReadElementContentAsFloat() => ReadFloat(reader.ReadElementContentAsString());
        public override int AttributeCount => reader.AttributeCount;
        public override string BaseURI => reader.BaseURI;
        public override int Depth => reader.Depth;
        public override bool EOF => reader.EOF;
        public override bool IsEmptyElement => reader.IsEmptyElement;
        public override string LocalName => reader.LocalName;
        public override string NamespaceURI => reader.NamespaceURI;
        public override XmlNameTable NameTable => reader.NameTable;
        public override XmlNodeType NodeType => reader.NodeType;
        public override string Prefix => reader.Prefix;
        public override ReadState ReadState => reader.ReadState;
        public override string Value => reader.Value;
        public override string GetAttribute(string name) => reader.GetAttribute(name);
        public override string GetAttribute(string name, string ns) => reader.GetAttribute(name, ns);
        public override string GetAttribute(int index) => reader.GetAttribute(index);
        public override string LookupNamespace(string prefix) => reader.LookupNamespace(prefix);
        public override bool MoveToAttribute(string name) => reader.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string ns) => reader.MoveToAttribute(name, ns);
        public override bool MoveToElement() => reader.MoveToElement();
        public override bool MoveToFirstAttribute() => reader.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => reader.MoveToNextAttribute();
        public override bool Read() => reader.Read();
        public override bool ReadAttributeValue() => reader.ReadAttributeValue();
        public override void ResolveEntity() => reader.ResolveEntity();
        public override void Close() => reader.Close();
    }
}
#endif
