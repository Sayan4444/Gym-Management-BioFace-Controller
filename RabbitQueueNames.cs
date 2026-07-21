namespace BioFacePoc
{
    // Canonical RabbitMQ queue names shared by the BioFace bridge and backend.
    // Environment variables may override them for non-standard deployments.
    static class RabbitQueueNames
    {
        public const string Commands = "bioface.commands";
        public const string Attendance = "bioface.attendance";
        public const string CommandResults = "bioface.command-results";
    }
}
