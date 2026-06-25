using MantraBioTimeDLL;
using System;
using System.Collections.Generic;
using System.Data;
using System.Runtime.Serialization;

namespace BioFacePoc
{
    class Commands
    {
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

        public string Execute(DeviceCommand command)
        {
            if (command == null || string.IsNullOrEmpty(command.Command))
            {
                return "{\"ok\":false,\"error\":\"missing_command\"}";
            }

            int connectCode = MantraBioTime.ConnectTCP(deviceId, deviceIp, devicePort, devicePassword, deviceType);
            if (connectCode != 0)
            {
                return "{\"ok\":false,\"command\":" + JsonString(command.Command) +
                       ",\"sdk_code\":" + connectCode +
                       ",\"sdk_message\":" + JsonString(FormatCode(connectCode)) + "}";
            }

            try
            {
                string normalized = command.Command.Trim().ToLowerInvariant();
                if (normalized == "get_user")
                {
                    List<DemographicsList> users = GetUser(command.UserId);
                    return "{\"ok\":true,\"command\":\"get_user\",\"users\":" + UsersJson(users) + "}";
                }

                if (normalized == "save_user" || normalized == "create_user" || normalized == "update_user")
                {
                    int code = SaveUser(command);
                    return "{\"ok\":" + Bool(code == 0) +
                           ",\"command\":\"save_user\"" +
                           ",\"sdk_code\":" + code +
                           ",\"sdk_message\":" + JsonString(FormatCode(code)) + "}";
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
            finally
            {
                MantraBioTime.DisConnectTCP(deviceId, deviceType);
            }
        }

        List<DemographicsList> GetUser(string userId)
        {
            List<DemographicsList> users = new List<DemographicsList>();
            MantraBioTime.GetUserInfo(deviceType, userId ?? "", ref users);
            return users;
        }

        int SaveUser(DeviceCommand command)
        {
            return SaveUser(
                command.UserId,
                command.Name ?? "",
                command.Password ?? "",
                command.Card ?? "",
                command.Privilege,
                command.Enabled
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
    }
}
