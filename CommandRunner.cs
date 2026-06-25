using MantraBioTimeDLL;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace BioFacePoc
{
    class CommandRunner
    {
        static readonly int DeviceID = AppConfig.DeviceID;
        static readonly string DeviceIP = AppConfig.DeviceIP;
        static readonly int DevicePort = AppConfig.DevicePort;
        static readonly int DevicePassword = AppConfig.DevicePassword;
        static readonly int DeviceType = AppConfig.DeviceType;
        static readonly int WorkerPort = AppConfig.CommandWorkerPort;

        static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0)
                {
                    RunWorkerServer();
                    return 0;
                }

                string json = Encoding.UTF8.GetString(Convert.FromBase64String(args[0]));
                DeviceCommand command = ParseJson<DeviceCommand>(json);
                Console.WriteLine(Execute(command));
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}");
                return 1;
            }
        }

        static void RunWorkerServer()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, WorkerPort);
            listener.Start();
            Console.WriteLine("BioFace command worker listening on 127.0.0.1:" + WorkerPort);

            while (true)
            {
                TcpClient client = listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(delegate { HandleWorkerClient(client); });
            }
        }

        static void HandleWorkerClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    StreamReader reader = new StreamReader(stream, Encoding.UTF8);
                    string encoded = reader.ReadLine();
                    string json = Encoding.UTF8.GetString(Convert.FromBase64String(encoded ?? ""));
                    DeviceCommand command = ParseJson<DeviceCommand>(json);
                    string result = Execute(command) + "\n";
                    byte[] response = Encoding.UTF8.GetBytes(result);
                    stream.Write(response, 0, response.Length);
                }
                catch (Exception ex)
                {
                    string result = "{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}\n";
                    byte[] response = Encoding.UTF8.GetBytes(result);
                    client.GetStream().Write(response, 0, response.Length);
                }
            }
        }

        static string Execute(DeviceCommand command)
        {
            if (command == null || string.IsNullOrEmpty(command.Command))
            {
                return "{\"ok\":false,\"error\":\"missing_command\"}";
            }

            int connectCode = MantraBioTime.ConnectTCP(DeviceID, DeviceIP, DevicePort, DevicePassword, DeviceType);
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
                MantraBioTime.DisConnectTCP(DeviceID, DeviceType);
            }
        }

        static List<DemographicsList> GetUser(string userId)
        {
            List<DemographicsList> users = new List<DemographicsList>();
            MantraBioTime.GetUserInfo(DeviceType, userId ?? "", ref users);
            return users;
        }

        static int SaveUser(DeviceCommand command)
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

        static int SaveUser(string userId, string name, string password, string card, int privilege, bool enabled)
        {
            int code = MantraBioTime.SetUserInfo(DeviceType, userId, name, password, card, privilege.ToString(), enabled);
            if (code == 0)
            {
                return code;
            }

            DataTable userTable = BuildUserTable(userId, name, password, card, privilege, enabled);
            return MantraBioTime.SetUserEnrollData(DeviceType, userId, userTable);
        }

        static int DeleteUser(string userId)
        {
            return MantraBioTime.DeleteEnrollData(DeviceType, userId ?? "");
        }

        static DataTable BuildUserTable(string userId, string name, string password, string card, int privilege, bool enabled)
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
            row["MachineNo"] = DeviceID;
            row["DeviceType"] = DeviceType;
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

        static T ParseJson<T>(string json)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
            {
                return (T)serializer.ReadObject(stream);
            }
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
            return "\"" + value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t") + "\"";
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
