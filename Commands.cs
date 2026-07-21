using MantraBioTimeDLL;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Runtime.Serialization;

namespace BioFacePoc
{
    class Commands
    {
        const int DeviceUserIdMin = 1;
        const int DeviceUserIdMax = 5000;
        const int DeviceNameMaxLength = 24;

        readonly int deviceId;
        readonly string deviceIp;
        readonly int devicePort;
        readonly int devicePassword;
        readonly int deviceType;
        readonly string deviceKey;

        public Commands(int deviceId, string deviceIp, int devicePort, int devicePassword, int deviceType, string deviceKey)
        {
            this.deviceId = deviceId;
            this.deviceIp = deviceIp;
            this.devicePort = devicePort;
            this.devicePassword = devicePassword;
            this.deviceType = deviceType;
            this.deviceKey = (deviceKey ?? "").Trim();
        }

        private static readonly object sdkLock = new object();
        private bool isConnected = false;

        public string Execute(DeviceCommand command)
        {
            if (command == null || string.IsNullOrEmpty(command.Command))
            {
                return "{\"ok\":false,\"error\":\"missing_command\"}";
            }

            string normalized = command.Command.Trim().ToLowerInvariant();
            string normalizedUserId;
            if (normalized == "get_device_snapshot")
            {
                normalizedUserId = "";
                if (string.IsNullOrWhiteSpace(command.RequestId))
                {
                    return SnapshotFailure(command, "missing_request_id", -1, "Snapshot requestId is required");
                }
                if (string.IsNullOrWhiteSpace(command.DeviceKey) ||
                    (!string.IsNullOrEmpty(deviceKey) && !string.Equals(command.DeviceKey.Trim(), deviceKey, StringComparison.Ordinal)))
                {
                    return SnapshotFailure(command, "device_key_mismatch", -1, "Snapshot was routed to a different biometric device");
                }
            }
            else if (normalized == "get_user" && string.IsNullOrWhiteSpace(command.UserId))
            {
                normalizedUserId = "";
            }
            else if (!TryNormalizeUserId(command.UserId, out normalizedUserId))
            {
                return "{\"ok\":false,\"error\":\"invalid_user_id\",\"message\":" +
                       JsonString("userId must be an integer between " + DeviceUserIdMin + " and " + DeviceUserIdMax) + "}";
            }
            command.UserId = normalizedUserId;
            command.Name = NormalizeDeviceName(command.Name ?? "");

            if (normalized == "save_user" || normalized == "create_user" || normalized == "update_user")
            {
                string validityError;
                if (!TryNormalizeValidity(command, out validityError))
                {
                    return "{\"ok\":false,\"error\":\"invalid_validity_window\",\"message\":" +
                           JsonString(validityError) + "}";
                }
            }

            lock (sdkLock)
            {
                if (!isConnected)
                {
                    int connectCode = MantraBioTime.ConnectTCP(deviceId, deviceIp, devicePort, devicePassword, deviceType);
                    if (connectCode != 0)
                    {
                        if (normalized == "get_device_snapshot")
                        {
                            return SnapshotFailure(command, "device_connect_failed", connectCode, FormatCode(connectCode));
                        }
                        return "{\"ok\":false,\"command\":" + JsonString(command.Command) +
                               ",\"sdk_code\":" + connectCode +
                               ",\"sdk_message\":" + JsonString(FormatCode(connectCode)) + "}";
                    }
                    isConnected = true;
                }

                try
                {
                    if (normalized == "get_device_snapshot")
                    {
                        return GetDeviceSnapshot(command);
                    }

                    if (normalized == "get_user")
                    {
                        List<DemographicsList> users = GetUser(command.UserId);
                        return "{\"ok\":true,\"command\":\"get_user\",\"users\":" + UsersJson(users) + "}";
                    }

                    if (normalized == "save_user" || normalized == "create_user" || normalized == "update_user")
                    {
                        int code = SaveUser(command);
                        if (code != 0)
                        {
                            return "{\"ok\":false" +
                                   ",\"command\":" + JsonString(normalized) +
                                   ",\"applicationUserId\":" + JsonString(command.ApplicationUserId) +
                                   ",\"userId\":" + JsonString(command.UserId) +
                                   ",\"sdk_code\":" + code +
                                   ",\"sdk_message\":" + JsonString(FormatCode(code)) + "}";
                        }

                        // Do not report provisioning as successful until the
                        // user can be read back from the physical terminal.
                        List<DemographicsList> users = GetUser(command.UserId);
                        string confirmedUserId = FindUserId(users, command.UserId);
                        if (confirmedUserId == null)
                        {
                            return "{\"ok\":false" +
                                   ",\"command\":" + JsonString(normalized) +
                                   ",\"applicationUserId\":" + JsonString(command.ApplicationUserId) +
                                   ",\"userId\":" + JsonString(command.UserId) +
                                   ",\"error\":\"device_user_not_found_after_save\"" +
                                   ",\"sdk_code\":0" +
                                   ",\"sdk_message\":" + JsonString("Save succeeded but the user could not be read back from the device") + "}";
                        }

                        return "{\"ok\":true" +
                               ",\"command\":" + JsonString(normalized) +
                               ",\"applicationUserId\":" + JsonString(command.ApplicationUserId) +
                               ",\"userId\":" + JsonString(confirmedUserId) +
                               ",\"users\":" + UsersJson(users) +
                               ",\"sdk_code\":0" +
                               ",\"validity_applied\":" + Bool(!string.IsNullOrEmpty(command.ValidFrom)) +
                               ",\"valid_from\":" + JsonString(command.ValidFrom) +
                               ",\"valid_to\":" + JsonString(command.ValidTo) +
                               ",\"sdk_message\":" + JsonString(FormatCode(0)) + "}";
                    }

                    if (normalized == "delete_user")
                    {
                        int code = DeleteUser(command.UserId);
                        return "{\"ok\":" + Bool(code == 0) +
                               ",\"command\":\"delete_user\"" +
                               ",\"sdk_code\":" + code +
                               ",\"sdk_message\":" + JsonString(FormatCode(code)) + "}";
                    }

                    return "{\"ok\":false,\"error\":\"unknown_command\",\"command\":" + JsonString(command.Command) + "}";
                }
                catch (Exception ex)
                {
                    isConnected = false;
                    throw ex;
                }
                finally
                {
                    // Removed the 1000ms Thread.Sleep here since it might cause issues and isn't needed with a lock.
                }
            }
        }

        string GetDeviceSnapshot(DeviceCommand command)
        {
            int code = MantraBioTime.DeviceInfo(deviceType);
            if (code != 0) return SnapshotFailure(command, "device_info_failed", code, FormatCode(code));

            code = MantraBioTime.CapacityInfo(deviceType);
            if (code != 0) return SnapshotFailure(command, "capacity_info_failed", code, FormatCode(code));

            string deviceTime = "";
            code = MantraBioTime.GetDeviceTime(deviceType, ref deviceTime);
            if (code != 0) return SnapshotFailure(command, "device_time_failed", code, FormatCode(code));

            List<DemographicsList> users = new List<DemographicsList>();
            List<BiometricsList> biometrics = new List<BiometricsList>();
            code = MantraBioTime.GetAllUserEnrollData(deviceType, ref users, ref biometrics);
            if (code != 0) return SnapshotFailure(command, "device_users_failed", code, FormatCode(code));

            DataTable logs = new DataTable();
            code = MantraBioTime.ReadAllLogData(deviceType, ref logs);
            if (code != 0) return SnapshotFailure(command, "device_logs_failed", code, FormatCode(code));

            return "{\"ok\":true" +
                   ",\"command\":\"get_device_snapshot\"" +
                   ",\"requestId\":" + JsonString(command.RequestId) +
                   ",\"deviceKey\":" + JsonString(command == null ? null : command.DeviceKey) +
                   ",\"captured_at\":" + JsonString(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)) +
                   ",\"device_time\":" + JsonString(deviceTime) +
                   ",\"device\":" + DeviceInfoJson() +
                   ",\"capacity\":" + CapacityInfoJson() +
                   ",\"users\":" + SnapshotUsersJson(users, biometrics) +
                   ",\"logs\":" + SnapshotLogsJson(logs) +
                   ",\"sdk_code\":0" +
                   ",\"sdk_message\":" + JsonString(FormatCode(0)) + "}";
        }

        string SnapshotFailure(DeviceCommand command, string error, int code, string message)
        {
            return "{\"ok\":false" +
                   ",\"command\":\"get_device_snapshot\"" +
                   ",\"requestId\":" + JsonString(command == null ? null : command.RequestId) +
                   ",\"deviceKey\":" + JsonString(command == null ? null : command.DeviceKey) +
                   ",\"error\":" + JsonString(error) +
                   ",\"sdk_code\":" + code +
                   ",\"sdk_message\":" + JsonString(message) + "}";
        }

        static string DeviceInfoJson()
        {
            return "{\"device_name\":" + JsonString(MantraBT_DeviceInfo.DeviceName) +
                   ",\"serial_number\":" + JsonString(MantraBT_DeviceInfo.SerialNumber) +
                   ",\"firmware_version\":" + JsonString(MantraBT_DeviceInfo.FirmwareVersion) +
                   ",\"platform\":" + JsonString(MantraBT_DeviceInfo.PlatForm) +
                   ",\"manufacturer\":" + JsonString(MantraBT_DeviceInfo.Manufacturer) +
                   ",\"manufacture_time\":" + JsonString(MantraBT_DeviceInfo.ManufactureTime) +
                   ",\"mac\":" + JsonString(MantraBT_DeviceInfo.Mac) +
                   ",\"fp_algorithm\":" + JsonString(MantraBT_DeviceInfo.FPAlg) +
                   ",\"face_algorithm\":" + JsonString(MantraBT_DeviceInfo.FaceAlg) + "}";
        }

        static string CapacityInfoJson()
        {
            return "{\"admin_count\":" + MantraBT_CapacityInfo.AdminCnt +
                   ",\"user_count\":" + MantraBT_CapacityInfo.UserCount +
                   ",\"fingerprint_count\":" + MantraBT_CapacityInfo.FpCnt +
                   ",\"attendance_log_count\":" + MantraBT_CapacityInfo.recordCnt +
                   ",\"password_count\":" + MantraBT_CapacityInfo.PwdCnt +
                   ",\"card_count\":" + MantraBT_CapacityInfo.CardCnt +
                   ",\"operation_log_count\":" + MantraBT_CapacityInfo.OpLogCnt +
                   ",\"face_count\":" + MantraBT_CapacityInfo.FaceCnt + "}";
        }

        static string SnapshotUsersJson(List<DemographicsList> users, List<BiometricsList> biometrics)
        {
            Dictionary<string, int> biometricCounts = new Dictionary<string, int>();
            foreach (BiometricsList biometric in biometrics)
            {
                string userId = biometric.UserId ?? "";
                if (!biometricCounts.ContainsKey(userId)) biometricCounts[userId] = 0;
                biometricCounts[userId]++;
            }

            List<string> items = new List<string>();
            foreach (DemographicsList user in users)
            {
                int biometricCount = biometricCounts.ContainsKey(user.UserId ?? "") ? biometricCounts[user.UserId ?? ""] : 0;
                items.Add("{\"user_id\":" + JsonString(user.UserId) +
                          ",\"name\":" + JsonString(user.UserName) +
                          ",\"privilege\":" + user.Privilege +
                          ",\"enabled\":" + Bool(user.IsEnabled) +
                          ",\"has_password\":" + Bool(!string.IsNullOrEmpty(user.pwd)) +
                          ",\"has_card\":" + Bool(!string.IsNullOrEmpty(user.Card)) +
                          ",\"biometric_count\":" + biometricCount + "}");
            }
            return "[" + string.Join(",", items.ToArray()) + "]";
        }

        static string SnapshotLogsJson(DataTable logs)
        {
            List<string> items = new List<string>();
            foreach (DataRow row in logs.Rows)
            {
                items.Add("{\"machine_no\":" + JsonString(RowStringAny(row, "MachineNo", "MachineNumber", "DeviceId")) +
                          ",\"device_type\":" + RowIntAny(row, "DeviceType") +
                          ",\"user_id\":" + JsonString(RowStringAny(row, "UserId", "UserID", "EnrollNumber", "EnrollNo")) +
                          ",\"verify_type\":" + JsonString(RowStringAny(row, "VerifyType", "VerifyStyle", "Status")) +
                          ",\"verify_mode\":" + JsonString(RowStringAny(row, "VerifyMode", "AttState", "PunchState")) +
                          ",\"device_time\":" + JsonString(RowDateTimeString(row, "VDateTime", "AttTime", "AttendanceTime", "DateTime")) + "}");
            }
            return "[" + string.Join(",", items.ToArray()) + "]";
        }

        static string RowStringAny(DataRow row, params string[] aliases)
        {
            DataColumn column = FindColumn(row, aliases);
            if (column == null || Convert.IsDBNull(row[column])) return "";
            DateTime dateTime;
            if (row[column] is DateTime)
            {
                dateTime = (DateTime)row[column];
                return dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            return Convert.ToString(row[column], CultureInfo.InvariantCulture) ?? "";
        }

        static string RowDateTimeString(DataRow row, params string[] aliases)
        {
            string value = RowStringAny(row, aliases).Trim();
            if (string.IsNullOrEmpty(value)) return "";
            DateTime parsed;
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed) ||
                DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out parsed))
            {
                return parsed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            double oaDate;
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out oaDate))
            {
                try { return DateTime.FromOADate(oaDate).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
                catch (ArgumentException) { }
            }
            return value;
        }

        static int RowIntAny(DataRow row, params string[] aliases)
        {
            int parsed;
            return int.TryParse(RowStringAny(row, aliases), out parsed) ? parsed : 0;
        }

        static DataColumn FindColumn(DataRow row, params string[] aliases)
        {
            if (row == null || row.Table == null || aliases == null) return null;
            foreach (string alias in aliases)
            {
                if (row.Table.Columns.Contains(alias)) return row.Table.Columns[alias];
            }
            foreach (DataColumn column in row.Table.Columns)
            {
                string normalizedColumn = NormalizeColumnName(column.ColumnName);
                foreach (string alias in aliases)
                {
                    if (normalizedColumn == NormalizeColumnName(alias)) return column;
                }
            }
            return null;
        }

        static string NormalizeColumnName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            char[] buffer = new char[value.Length];
            int length = 0;
            foreach (char character in value)
            {
                if (char.IsLetterOrDigit(character)) buffer[length++] = char.ToLowerInvariant(character);
            }
            return new string(buffer, 0, length);
        }

        List<DemographicsList> GetUser(string userId)
        {
            List<DemographicsList> users = new List<DemographicsList>();
            if (string.IsNullOrEmpty(userId))
            {
                List<BiometricsList> biometrics = new List<BiometricsList>();
                MantraBioTime.GetAllUserEnrollData(deviceType, ref users, ref biometrics);
            }
            else
            {
                MantraBioTime.GetUserInfo(deviceType, userId, ref users);
            }
            return users;
        }

        int SaveUser(DeviceCommand command)
        {
            int code = SaveUser(
                command.UserId,
                command.Name ?? "",
                command.Password ?? "",
                command.Card ?? "",
                command.Privilege,
                command.Enabled
            );
            if (code != 0 || string.IsNullOrEmpty(command.ValidFrom))
            {
                return code;
            }

            // The SDK manual defines this as the device-native access period.
            // Keeping the demographic and biometric templates enrolled while
            // changing only this window lets the terminal reject expired users
            // without a backend job having to delete or disable them.
            return MantraBioTime.SetUserValidDate(
                deviceType,
                command.UserId,
                command.ValidFrom,
                command.ValidTo
            );
        }

        int SaveUser(string userId, string name, string password, string card, int privilege, bool enabled)
        {
            int code = MantraBioTime.SetUserInfo(deviceType, userId, name, password, card, privilege.ToString(), enabled);
            if (code == 0)
            {
                return code;
            }

            DataTable userTable = BuildUserTable(userId, name, password, card, privilege, enabled);
            return MantraBioTime.SetUserEnrollData(deviceType, userId, userTable);
        }

        int DeleteUser(string userId)
        {
            return MantraBioTime.DeleteEnrollData(deviceType, userId ?? "");
        }

        static bool TryNormalizeUserId(string value, out string normalized)
        {
            int parsed;
            if (!int.TryParse((value ?? "").Trim(), out parsed) ||
                parsed < DeviceUserIdMin || parsed > DeviceUserIdMax)
            {
                normalized = null;
                return false;
            }
            normalized = parsed.ToString();
            return true;
        }

        static string NormalizeDeviceName(string value)
        {
            return value.Length <= DeviceNameMaxLength
                ? value
                : value.Substring(0, DeviceNameMaxLength);
        }

        static bool TryNormalizeValidity(DeviceCommand command, out string error)
        {
            bool hasFrom = !string.IsNullOrWhiteSpace(command.ValidFrom);
            bool hasTo = !string.IsNullOrWhiteSpace(command.ValidTo);
            if (!hasFrom && !hasTo)
            {
                error = null;
                return true;
            }
            if (!hasFrom || !hasTo)
            {
                error = "validFrom and validTo must be supplied together in yyyy-MM-dd format";
                return false;
            }

            DateTime from;
            DateTime to;
            if (!DateTime.TryParseExact(command.ValidFrom.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out from) ||
                !DateTime.TryParseExact(command.ValidTo.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out to))
            {
                error = "validFrom and validTo must use yyyy-MM-dd format";
                return false;
            }
            if (from > to)
            {
                error = "validFrom cannot be later than validTo";
                return false;
            }

            command.ValidFrom = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            command.ValidTo = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            error = null;
            return true;
        }

        DataTable BuildUserTable(string userId, string name, string password, string card, int privilege, bool enabled)
        {
            DataTable table = new DataTable();
            table.Columns.Add("Index", typeof(int));
            table.Columns.Add("MachineNo", typeof(int));
            table.Columns.Add("DeviceType", typeof(int));
            table.Columns.Add("UserId", typeof(string));
            table.Columns.Add("UserName", typeof(string));
            table.Columns.Add("pwd", typeof(string));
            table.Columns.Add("Card", typeof(string));
            table.Columns.Add("Privilege", typeof(int));
            table.Columns.Add("IsEnabled", typeof(bool));
            table.Columns.Add("InputNo", typeof(int));
            table.Columns.Add("Template", typeof(byte[]));

            DataRow row = table.NewRow();
            row["Index"] = 1;
            row["MachineNo"] = deviceId;
            row["DeviceType"] = deviceType;
            row["UserId"] = userId;
            row["UserName"] = name;
            row["pwd"] = password;
            row["Card"] = card;
            row["Privilege"] = privilege;
            row["IsEnabled"] = enabled;
            row["InputNo"] = DBNull.Value;
            row["Template"] = DBNull.Value;
            table.Rows.Add(row);

            return table;
        }

        static string UsersJson(List<DemographicsList> users)
        {
            List<string> items = new List<string>();
            foreach (DemographicsList user in users)
            {
                items.Add("{\"machine_no\":" + user.MachineNo +
                          ",\"device_type\":" + user.DeviceType +
                          ",\"user_id\":" + JsonString(user.UserId) +
                          ",\"name\":" + JsonString(user.UserName) +
                          ",\"password\":" + JsonString(user.pwd) +
                          ",\"card\":" + JsonString(user.Card) +
                          ",\"privilege\":" + user.Privilege +
                          ",\"enabled\":" + Bool(user.IsEnabled) + "}");
            }

            return "[" + string.Join(",", items.ToArray()) + "]";
        }

        static string FindUserId(List<DemographicsList> users, string expectedUserId)
        {
            foreach (DemographicsList user in users)
            {
                string normalized;
                if (TryNormalizeUserId(user.UserId, out normalized) && normalized == expectedUserId)
                {
                    return normalized;
                }
            }
            return null;
        }

        static string FormatCode(int code)
        {
            return code + " (" + MantraBioTimeException.MsgCode(code) + ")";
        }

        static string Bool(bool value)
        {
            return value ? "true" : "false";
        }

        static string JsonString(string value)
        {
            if (value == null) return "null";
            return "\"" + JsonEscape(value) + "\"";
        }

        static string JsonEscape(string value)
        {
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }
    }

    [DataContract]
    class DeviceCommand
    {
        [DataMember(Name = "command")]
        public string Command;

        [DataMember(Name = "requestId", EmitDefaultValue = false)]
        public string RequestId;

        [DataMember(Name = "deviceKey", EmitDefaultValue = false)]
        public string DeviceKey;

        [DataMember(Name = "applicationUserId", EmitDefaultValue = false)]
        public string ApplicationUserId;

        [DataMember(Name = "userId")]
        public string UserId;

        [DataMember(Name = "name")]
        public string Name;

        [DataMember(Name = "password")]
        public string Password;

        [DataMember(Name = "card")]
        public string Card;

        [DataMember(Name = "privilege")]
        public int Privilege;

        [DataMember(Name = "enabled")]
        public bool Enabled = true;

        [DataMember(Name = "validFrom", EmitDefaultValue = false)]
        public string ValidFrom;

        [DataMember(Name = "validTo", EmitDefaultValue = false)]
        public string ValidTo;
    }
}
