using RabbitMQ.Client;
using System;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.IO;
using System.Text;

namespace BioFacePoc
{
    class AttendancePublisher : IDisposable
    {
        readonly RabbitMqConnection rabbit;
        readonly string queue;
        readonly object publishLock = new object();
        IModel channel;

        public AttendancePublisher(RabbitMqConnection rabbit, string queue)
        {
            this.rabbit = rabbit;
            this.queue = queue;
        }

        public string Queue
        {
            get { return queue; }
        }

        public void Publish(AttendanceEvent attendanceEvent)
        {
            byte[] body = Serialize(attendanceEvent);
            lock (publishLock)
            {
                EnsureChannel();
                IBasicProperties properties = channel.CreateBasicProperties();
                properties.Persistent = true;
                properties.ContentType = "application/json";
                properties.MessageId = attendanceEvent.EventId;
                long unixTime = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                properties.Timestamp = new AmqpTimestamp(unixTime);

                try
                {
                    channel.BasicPublish("", queue, true, properties, body);
                    channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
                }
                catch
                {
                    CloseChannel();
                    throw;
                }
            }
        }

        void EnsureChannel()
        {
            if (channel != null && channel.IsOpen) return;
            CloseChannel();
            channel = rabbit.CreateChannel();
            channel.QueueDeclare(queue, true, false, false, null);
            channel.ConfirmSelect();
        }

        static byte[] Serialize(AttendanceEvent attendanceEvent)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AttendanceEvent));
            using (MemoryStream stream = new MemoryStream())
            {
                serializer.WriteObject(stream, attendanceEvent);
                return stream.ToArray();
            }
        }

        void CloseChannel()
        {
            if (channel != null)
            {
                channel.Dispose();
                channel = null;
            }
        }

        public void Dispose()
        {
            lock (publishLock)
            {
                CloseChannel();
            }
        }
    }

    [DataContract]
    class AttendanceEvent
    {
        [DataMember(Name = "eventId")]
        public string EventId;

        [DataMember(Name = "machineNo")]
        public string MachineNo;

        [DataMember(Name = "deviceType")]
        public int DeviceType;

        [DataMember(Name = "userId")]
        public string UserId;

        [DataMember(Name = "verifyType")]
        public string VerifyType;

        [DataMember(Name = "verifyMode")]
        public string VerifyMode;

        [DataMember(Name = "attendanceTime")]
        public string AttendanceTime;

        [DataMember(Name = "serialNo")]
        public string SerialNo;
    }
}
