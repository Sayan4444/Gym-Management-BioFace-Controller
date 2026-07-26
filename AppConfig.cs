using System;
using System.Collections.Generic;
using System.IO;

namespace BioFacePoc
{
    static class AppConfig
    {
        static readonly Dictionary<string, string> EnvValues = LoadEnvFile();

        public static readonly int DeviceID = GetInt("DEVICE_ID");
        public static readonly string DeviceIP = GetRequired("DEVICE_IP");
        public static readonly int DevicePort = GetInt("DEVICE_PORT");
        public static readonly int DevicePassword = GetInt("DEVICE_PASSWORD");
        public static readonly int DeviceType = GetInt("DEVICE_TYPE");
        // Empty keeps existing single-device development installs compatible.
        // Production bridges should set the gym-specific key shown by the backend.
        public static readonly string DeviceKey = GetStringOrDefault("BIOMETRIC_DEVICE_KEY", "");

        public static readonly string AttendanceIP = GetRequired("ATTENDANCE_IP");
        public static readonly string AttendancePort = GetRequired("ATTENDANCE_PORT");
        public static readonly string RabbitConnectionString = GetRequired("RABBITMQ_CONNECTION_STRING");
        // Physical terminal scans are production events. Development attendance is produced only by the simulator script and never by this service.
        public static readonly string RabbitAttendanceQueue = RabbitQueueNames.AttendanceProd;
        public static readonly string RabbitCommandQueue = RabbitQueueNames.Commands;
        public static readonly string RabbitCommandResultQueue = RabbitQueueNames.CommandResults;
        public static readonly HashSet<string> RabbitAllowedCommandResultQueues = new HashSet<string>(
            new string[] {
                RabbitQueueNames.CommandResults,
                RabbitQueueNames.CommandResultsProd,
                RabbitQueueNames.CommandResultsDev
            },
            StringComparer.Ordinal);
        public static readonly int RabbitMaxRetries = GetIntOrDefault("RABBITMQ_MAX_RETRIES", 3);

        static Dictionary<string, string> LoadEnvFile()
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string path = FindEnvPath();
            if (path == null)
            {
                return values;
            }

            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("export ")) line = line.Substring("export ".Length).Trim();

                int equals = line.IndexOf('=');
                if (equals <= 0) continue;

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                values[key] = Unquote(value);
            }

            return values;
        }

        static string FindEnvPath()
        {
            string currentDirectory = Path.Combine(Directory.GetCurrentDirectory(), ".env");
            if (File.Exists(currentDirectory)) return currentDirectory;

            string appDirectory = AppDomain.CurrentDomain.BaseDirectory;
            string appEnv = Path.Combine(appDirectory, ".env");
            if (File.Exists(appEnv)) return appEnv;

            DirectoryInfo parent = Directory.GetParent(appDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent != null)
            {
                string parentEnv = Path.Combine(parent.FullName, ".env");
                if (File.Exists(parentEnv)) return parentEnv;
            }

            return null;
        }

        static string GetRequired(string key)
        {
            string value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(value)) return value;

            if (EnvValues.ContainsKey(key) && !string.IsNullOrEmpty(EnvValues[key]))
            {
                return EnvValues[key];
            }

            throw new InvalidOperationException("Missing required configuration value: " + key);
        }

        static int GetInt(string key)
        {
            string value = GetRequired(key);
            int parsed;
            if (!int.TryParse(value, out parsed))
            {
                throw new InvalidOperationException("Configuration value must be an integer: " + key);
            }

            return parsed;
        }

        static int GetIntOrDefault(string key, int defaultValue)
        {
            string value = Environment.GetEnvironmentVariable(key);
            if (string.IsNullOrEmpty(value) && EnvValues.ContainsKey(key))
            {
                value = EnvValues[key];
            }

            if (string.IsNullOrEmpty(value))
            {
                return defaultValue;
            }

            int parsed;
            if (!int.TryParse(value, out parsed))
            {
                throw new InvalidOperationException("Configuration value must be an integer: " + key);
            }

            return parsed;
        }

        static string GetStringOrDefault(string key, string defaultValue)
        {
            string value = Environment.GetEnvironmentVariable(key);
            if (string.IsNullOrEmpty(value) && EnvValues.ContainsKey(key))
            {
                value = EnvValues[key];
            }
            return string.IsNullOrEmpty(value) ? defaultValue : value;
        }

        static string Unquote(string value)
        {
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[value.Length - 1] == '"') ||
                 (value[0] == '\'' && value[value.Length - 1] == '\'')))
            {
                return value.Substring(1, value.Length - 2);
            }

            return value;
        }
    }
}
