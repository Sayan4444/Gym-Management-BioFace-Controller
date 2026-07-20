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

        public Commands(int deviceId, string deviceIp, int devicePort, int devicePassword, int deviceType)
        {
            this.deviceId = deviceId;
            this.deviceIp = deviceIp;
            this.devicePort = devicePort;
            this.devicePassword = devicePassword;
            this.deviceType = deviceType;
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
            if (normalized == "get_user" && string.IsNullOrWhiteSpace(command.UserId))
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
                        return "{\"ok\":false,\"command\":" + JsonString(command.Command) +
                               ",\"sdk_code\":" + connectCode +
                               ",\"sdk_message\":" + JsonString(FormatCode(connectCode)) + "}";
                    }
                    isConnected = true;
                }

                try
                {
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
