using System;
using System.Collections.Generic;
using System.Data;
using MantraBioTimeDLL;

class TestUserCrud
{
    static string Code(int result)
    {
        return result + " (" + MantraBioTimeException.MsgCode(result) + ")";
    }

    static void PrintUsers(string label, List<DemographicsList> users)
    {
        Console.WriteLine(label + " count=" + users.Count);
        foreach (var user in users)
        {
            Console.WriteLine(
                "UserId=" + user.UserId +
                " UserName=" + user.UserName +
                " Password=" + user.pwd +
                " Card=" + user.Card +
                " Privilege=" + user.Privilege +
                " Enabled=" + user.IsEnabled
            );
        }
    }

    static int Main()
    {
        const int deviceType = 2;
        const string userId = "9901";

        int connect = MantraBioTime.ConnectTCP(1, "172.26.125.68", 5005, 0, deviceType);
        Console.WriteLine("ConnectTCP result=" + Code(connect));
        if (connect != 0) return 10;

        try
        {
            var before = new List<DemographicsList>();
            int getBefore = MantraBioTime.GetUserInfo(deviceType, userId, ref before);
            Console.WriteLine("Get before result=" + Code(getBefore));
            PrintUsers("Before", before);

            if (before.Count > 0)
            {
                Console.WriteLine("Refusing to overwrite existing test user " + userId);
                return 20;
            }

            int create = MantraBioTime.SetUserInfo(deviceType, userId, "Go POC Test", "123456", "", "0", true);
            Console.WriteLine("Create SetUserInfo result=" + Code(create));
            if (create != 0)
            {
                DataTable tbl = BuildUserTable(userId, "Go POC Test", "123456");
                create = MantraBioTime.SetUserEnrollData(deviceType, userId, tbl);
                Console.WriteLine("Create SetUserEnrollData result=" + Code(create));
            }
            if (create != 0) return 30;

            var afterCreate = new List<DemographicsList>();
            int getAfterCreate = MantraBioTime.GetUserInfo(deviceType, userId, ref afterCreate);
            Console.WriteLine("Get after create result=" + Code(getAfterCreate));
            PrintUsers("AfterCreate", afterCreate);
            if (getAfterCreate != 0 || afterCreate.Count == 0) return 40;

            int update = MantraBioTime.SetUserInfo(deviceType, userId, "Go POC Updated", "654321", "", "0", true);
            Console.WriteLine("Update SetUserInfo result=" + Code(update));
            if (update != 0)
            {
                DataTable tbl = BuildUserTable(userId, "Go POC Updated", "654321");
                update = MantraBioTime.SetUserEnrollData(deviceType, userId, tbl);
                Console.WriteLine("Update SetUserEnrollData result=" + Code(update));
            }
            if (update != 0) return 50;

            var afterUpdate = new List<DemographicsList>();
            int getAfterUpdate = MantraBioTime.GetUserInfo(deviceType, userId, ref afterUpdate);
            Console.WriteLine("Get after update result=" + Code(getAfterUpdate));
            PrintUsers("AfterUpdate", afterUpdate);
            if (getAfterUpdate != 0 || afterUpdate.Count == 0) return 60;

            int delete = MantraBioTime.DeleteEnrollData(deviceType, userId);
            Console.WriteLine("DeleteEnrollData result=" + Code(delete));
            if (delete != 0) return 70;

            var afterDelete = new List<DemographicsList>();
            int getAfterDelete = MantraBioTime.GetUserInfo(deviceType, userId, ref afterDelete);
            Console.WriteLine("Get after delete result=" + Code(getAfterDelete));
            PrintUsers("AfterDelete", afterDelete);

            return afterDelete.Count == 0 ? 0 : 80;
        }
        finally
        {
            MantraBioTime.DisConnectTCP(1, deviceType);
        }
    }

    static DataTable BuildUserTable(string userId, string name, string password)
    {
        DataTable tbl = new DataTable();
        tbl.Columns.Add("Index", typeof(int));
        tbl.Columns.Add("MachineNo", typeof(int));
        tbl.Columns.Add("DeviceType", typeof(int));
        tbl.Columns.Add("UserId", typeof(string));
        tbl.Columns.Add("UserName", typeof(string));
        tbl.Columns.Add("pwd", typeof(string));
        tbl.Columns.Add("Card", typeof(string));
        tbl.Columns.Add("Privilege", typeof(int));
        tbl.Columns.Add("IsEnabled", typeof(bool));
        tbl.Columns.Add("InputNo", typeof(int));
        tbl.Columns.Add("Template", typeof(byte[]));

        DataRow row = tbl.NewRow();
        row["Index"] = 1;
        row["MachineNo"] = 1;
        row["DeviceType"] = 2;
        row["UserId"] = userId;
        row["UserName"] = name;
        row["pwd"] = password;
        row["Card"] = "";
        row["Privilege"] = 0;
        row["IsEnabled"] = true;
        row["InputNo"] = DBNull.Value;
        row["Template"] = DBNull.Value;
        tbl.Rows.Add(row);
        return tbl;
    }
}
