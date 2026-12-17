namespace MobiMetadata
{
    public class MobiMetadataException : Exception
    {
        public DiagnosticCode Code { get; }

        public MobiMetadataException(string message) : this(message, DiagnosticCode.InvalidData) { }

        public MobiMetadataException(string message, DiagnosticCode code) : base(message) => Code = code;
    }
}
