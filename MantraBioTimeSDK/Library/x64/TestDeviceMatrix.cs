using System;
using MantraBioTimeDLL;

class TestDeviceMatrix
{
    static void Main()
    {
        int[] deviceTypes = { 1, 2 };
        int[] passwords = { 0 };

        foreach (int deviceType in deviceTypes)
        {
            foreach (int password in passwords)
            {
                Console.WriteLine("Trying type=" + deviceType + " password=" + password);
                int result = MantraBioTime.ConnectTCP(1, "172.26.125.68", 5005, password, deviceType);
                Console.WriteLine("ConnectTCP result: " + result);
            }
        }
    }
}
