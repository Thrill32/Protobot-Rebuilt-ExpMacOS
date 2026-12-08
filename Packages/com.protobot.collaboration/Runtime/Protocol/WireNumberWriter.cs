#if UNITY_5_3_OR_NEWER
using System;
using System.Globalization;
using System.Xml;

namespace Protobot.Collaboration {
    internal sealed class WireNumberWriter : XmlDictionaryWriter {
        private readonly XmlDictionaryWriter writer;
        public WireNumberWriter(XmlDictionaryWriter writer) { this.writer = writer; }

        // Mono's shortest format uses its own parser to check round trips.
        // Explicit precision is sufficient even when the helper's parser rounds differently.
        public override void WriteValue(double value) {
            if (double.IsNaN(value) || double.IsInfinity(value)) writer.WriteValue(value);
            else writer.WriteString(value.ToString("G17", CultureInfo.InvariantCulture));
        }
        public override void WriteValue(float value) {
            if (float.IsNaN(value) || float.IsInfinity(value)) writer.WriteValue(value);
            else writer.WriteString(value.ToString("G9", CultureInfo.InvariantCulture));
        }
        public override WriteState WriteState => writer.WriteState;
        public override string LookupPrefix(string ns) => writer.LookupPrefix(ns);
        public override void WriteStartDocument() => writer.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => writer.WriteStartDocument(standalone);
        public override void WriteEndDocument() => writer.WriteEndDocument();
        public override void WriteDocType(string name, string pubid, string sysid, string subset) => writer.WriteDocType(name, pubid, sysid, subset);
        public override void WriteStartElement(string prefix, string localName, string ns) => writer.WriteStartElement(prefix, localName, ns);
        public override void WriteEndElement() => writer.WriteEndElement();
        public override void WriteFullEndElement() => writer.WriteFullEndElement();
        public override void WriteStartAttribute(string prefix, string localName, string ns) => writer.WriteStartAttribute(prefix, localName, ns);
        public override void WriteEndAttribute() => writer.WriteEndAttribute();
        public override void WriteCData(string text) => writer.WriteCData(text);
        public override void WriteComment(string text) => writer.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string text) => writer.WriteProcessingInstruction(name, text);
        public override void WriteEntityRef(string name) => writer.WriteEntityRef(name);
        public override void WriteCharEntity(char ch) => writer.WriteCharEntity(ch);
        public override void WriteWhitespace(string ws) => writer.WriteWhitespace(ws);
        public override void WriteString(string text) => writer.WriteString(text);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) => writer.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) => writer.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) => writer.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => writer.WriteRaw(data);
        public override void WriteBase64(byte[] buffer, int index, int count) => writer.WriteBase64(buffer, index, count);
        public override void Flush() => writer.Flush();
        public override void Close() => writer.Close();
    }
}
#endif
