namespace BioFacePoc
{
    // Canonical RabbitMQ queue names shared by the BioFace bridge and backend.
    // Environment variables may override them for non-standard deployments.
    static class RabbitQueueNames
    {
        public const string Commands = "bioface.commands";
        public const string AttendanceProd = "bioface.attendance.prod";
        public const string AttendanceDev = "bioface.attendance.dev";
        public const string CommandResults = "bioface.command-results";
        public const string CommandResultsProd = "bioface.command-results.prod";
        public const string CommandResultsDev = "bioface.command-results.dev";
    }
}
