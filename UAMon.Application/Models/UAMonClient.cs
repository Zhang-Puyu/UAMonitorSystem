using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Opc.Ua;
using Opc.Ua.Client;
using Siemens.UAClientHelper;

namespace UAMon.Application.Models
{
    internal struct DataStruct
    {
        public Variant Value;
        public DateTime SourceTimestamp;
        public DateTime SeverTimestamp;
        public long ClientTimestamp;
    }

    public class UAMonClient
    {
        public UAMonClient(string nodeIdString)
        {
            NodeIdString = nodeIdString;
        }
        
        ~UAMonClient()
        {
            if (Session != null && !Session.Disposed)
            {
                try {
                    Subscription?.Delete(true);
                }
                catch { }
                UAClientHelperAPI.Disconnect();
                Session = UAClientHelperAPI.Session;
            }
        }

        public static EndpointDescription EndpointDescription { get; set; }
        public static string Username { get; set; }
        public static string Password { get; set; }

        public static Action<string>? ShowErrorMessage { get; set; }
        public static Action<string>? ShowInfoMessage { get; set; }

        /// <summary>
        /// 高精度计时器
        /// </summary>
        public static Stopwatch Stopwatch { get; set; }
        /// <summary>
        /// 订阅间隔时间，单位为毫秒
        /// </summary>
        public static int SubscriptionInterval { get; set; } = 1000;
        /// <summary>
        /// 订阅名称
        /// </summary>
        public static string SubscriptionName { get; set; } = "Subscription";
        /// <summary>
        /// 数据存储路径
        /// </summary>
        public static string Workpath { get; set; }

        #region 节点监控

        private readonly List<DataStruct> DataList = new List<DataStruct>();

        private Session? Session;
        private Subscription? Subscription;
        private MonitoredItem? MonitoredItem;

        private UAClientHelperAPI UAClientHelperAPI = new UAClientHelperAPI();

        public string NodeIdString { get; private set; }

        // 取NodeIdString最后一个/分隔符后的字符串作为节点名称
        public string NodeName => NodeIdString.Contains('/') ? NodeIdString[(NodeIdString.LastIndexOf('/') + 1)..] : NodeIdString;

        public void Connect()
        {
            if (Session != null && !Session.Disposed)
            {
                try
                {
                    Subscription?.Delete(true);
                }
                catch
                {
                }
                UAClientHelperAPI.Disconnect();
                Session = UAClientHelperAPI.Session;
            }
            else
            {
                try
                {
                    UAClientHelperAPI.KeepAliveNotification = new KeepAliveEventHandler(Notification_KeepAlive);
                    UAClientHelperAPI.CertificateValidationNotification = new CertificateValidationEventHandler(Notification_ServerCertificate);

                    // 创建链接
                    UAClientHelperAPI.Connect(EndpointDescription, true, Username, Password).Wait();
                    // 提取会话对象对OPCUA会话进行直接交互
                    Session = UAClientHelperAPI.Session;
                }
                catch (Exception ex)
                {
                    ShowErrorMessage?.Invoke("连接服务器失败：\n" + ex.Message);
                }
            }
        }

        public void Monitor()
        {
            if (Subscription == null)
            {
                try
                {
                    DataList.Clear();

                    // 使用不同的监视项名称以正确分配到通知事件
                    string monitoredItemName = NodeIdString;
                    //间隔1000ms，对subscriptionName进行订阅
                    Subscription = UAClientHelperAPI.Subscribe(SubscriptionInterval, SubscriptionName);
                    //创建监视项，指定监视模式
                    MonitoredItem = UAClientHelperAPI.AddMonitoredItem(Subscription, NodeIdString, NodeIdString, 1);
                    //添加监视项变化通知事件，监控数据发生变化时触发，Notification_MonitoredItem为委托实例的处理方法
                    UAClientHelperAPI.ItemChangedNotification += new MonitoredItemNotificationEventHandler(Notification_MonitoredItem);
                }
                catch (Exception ex)
                {
                    ShowErrorMessage?.Invoke("获取子节点失败：\n" + ex.Message);
                }
            }
            else
            {
                if (Subscription != null)
                {
                    try
                    {
                        // 删除监视项
                        UAClientHelperAPI.RemoveSubscription(Subscription);
                        Subscription = null;
                        MonitoredItem = null;

                        SaveMonitoredItemData();
                    }
                    catch (Exception ex)
                    {
                        ShowErrorMessage?.Invoke("取消订阅失败：\n" + ex.Message);
                    }
                }
            }
        }

        private void Notification_MonitoredItem(MonitoredItem monitoredItem, MonitoredItemNotificationEventArgs e)
        {
            //从监控事件中获取监视项变化通知的值
            if (e.NotificationValue is MonitoredItemNotification notification)
            {
                DataList.Add(new DataStruct
                {
                    Value = notification.Value.WrappedValue,
                    SourceTimestamp = notification.Value.SourceTimestamp,
                    SeverTimestamp = notification.Value.ServerTimestamp,
                    ClientTimestamp = Stopwatch.ElapsedMilliseconds
                });
            }
        }

        public void SaveMonitoredItemData()
        {
            string fileName = NodeIdString[(NodeIdString.IndexOf('/') + 1)..].Replace('/', '_');
            using (StreamWriter writer = new StreamWriter(Path.Combine(Workpath, $"{fileName}.csv")))
            {
                // 写入CSV文件头
                writer.WriteLine("SourceTimestamp,ServerTimestamp,ClientTimestamp,NodeValue");
                // 写入每个监视项的值和时间戳
                for (int i = 0; i < DataList.Count; i++)
                    writer.WriteLine($" {DataList[i].SourceTimestamp:HH:mm:ss.fff},{DataList[i].SeverTimestamp:HH:mm:ss.fff},{DataList[i].ClientTimestamp},{DataList[i].Value}");
                writer.Close();
            }
            DataList.Clear();
        }

        #region OPCUA事件

        /// <summary>
        /// 服务器证书验证事件处理
        /// </summary>
        /// <param name="cert"></param>
        /// <param name="e"></param>
        private void Notification_ServerCertificate(CertificateValidator cert, CertificateValidationEventArgs e)
        {
            //Handle certificate here
            //To accept a certificate manually move it to the rootEle folder (Start > mmc.exe > add snap-in > certificates)
            //Or handle via UAClientCertForm
            try
            {
                //Search for the server's certificate in store; if found -> accept
                X509Store store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                X509CertificateCollection certCol = store.Certificates.Find(X509FindType.FindByThumbprint, e.Certificate.Thumbprint, true);
                store.Close();
                if (certCol.Capacity > 0)
                {
                    e.Accept = true;
                }

                //Show cert dialog if cert hasn't been accepted yet
                else
                {
                    e.Accept = true;

                    store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
                    store.Open(OpenFlags.ReadWrite);
                    store.Add(e.Certificate);
                    store.Close();
                }
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke("服务器证书验证失败：\n" + ex.Message);
            }
        }

        /// <summary>
        /// 保持连接事件
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Notification_KeepAlive(Session sender, KeepAliveEventArgs e)
        {
            try
            {
                // check for events from discarded sessions.
                if (!ReferenceEquals(sender, Session))
                {
                    return;
                }

                // check for disconnected session.
                if (!ServiceResult.IsGood(e.Status))
                {
                    // try reconnecting using the existing session state
                    Session.Reconnect();
                }
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke("保持连接失败：\n" + ex.Message);
            }
        }
        #endregion

        #endregion
    }
}
