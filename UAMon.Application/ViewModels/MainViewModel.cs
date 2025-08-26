using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.WindowsAPICodePack.Dialogs;
using Opc.Ua;
using Opc.Ua.Client;
using Siemens.UAClientHelper;
using UAMon.Application.Models;
using UAMon.Application.ViewModels.ControlsViewModels;
using MessageBox = System.Windows.MessageBox;

using Path = System.IO.Path;
using TreeView = System.Windows.Controls.TreeView;

namespace UAMon.Application.ViewModels
{
    public partial class MainViewModel : ObservableObject
    {
        #region 弹框提示
        public static Action<string> ShowErrorMessage { get; set; } =
            msg => MessageBox.Show(msg, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        public static Action<string> ShowInfoMessage { get; set; } =
            msg => MessageBox.Show(msg, "信息", MessageBoxButton.OK, MessageBoxImage.Information);
        #endregion 

        #region 构造函数
        public MainViewModel()
        {
            UAMonClient.ShowErrorMessage = ShowErrorMessage;
            UAMonClient.ShowInfoMessage  = ShowInfoMessage;

            ImportCommonNodeCollection();

            // 启动一个后台任务来更新硬件使用情况
            Task.Run(async () => {
                while (true)
                {
                    UpdateHardwareUsage();
                    await Task.Delay(1000);
                }
            });
        }

        private readonly UAClientHelperAPI UAClientHelperAPI = new UAClientHelperAPI();

        #endregion

        #region 获取端点
        /// <summary>
        /// 服务器地址
        /// </summary>
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(FindEndpointsCommand))]
        private string url = "opc.tcp://192.168.214.1:4840";

        [ObservableProperty]
        private ObservableCollection<string> endpointsStringCollection = new();

        private List<EndpointDescription> EndpointsDescriptionList = new();

        private bool CanFindEndpoints() => !string.IsNullOrWhiteSpace(Url);
        [RelayCommand(CanExecute = nameof(CanFindEndpoints))]
        private void FindEndpoints()
        {
            EndpointsStringCollection.Clear();
            EndpointsDescriptionList.Clear();

            try
            {
                bool foundEndpoints = false;

                foreach (ApplicationDescription ad in UAClientHelperAPI.FindServers(Url))
                {
                    foreach (string url in ad.DiscoveryUrls)
                    {
                        try
                        {
                            // 获取服务器端点信息
                            EndpointDescriptionCollection endpoints = UAClientHelperAPI.GetEndpoints(url);
                            foundEndpoints = foundEndpoints || endpoints.Count > 0;
                            foreach (EndpointDescription ep in endpoints)
                            {
                                // 提取出实际的安全策略信息
                                string securityPolicy = ep.SecurityPolicyUri.Remove(0, 42);
                                string key = "[" + ad.ApplicationName + "] " + " [" + ep.SecurityMode + "] " +
                                    " [" + securityPolicy + "] " + " [" + ep.EndpointUrl + "]";

                                EndpointsStringCollection.Add(key);
                                EndpointsDescriptionList.Add(ep);
                            }
                        }
                        catch (ServiceResultException sre)
                        {
                            // 如果在 ad.DiscoveryUrls 中的某个 URL 无法访问，UAClientHelperAPI 将抛出异常
                            ShowErrorMessage?.Invoke("找到了不可访问的端点（这个不用管）：\n" + sre.Message);
                        }
                    }
                    if (!foundEndpoints)
                        ShowErrorMessage?.Invoke("找不到任何可用的端点");
                }
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke("获取端点信息失败：\n" + ex.Message);
            }
        }
        #endregion

        #region 连接端点
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ConnectEndpointCommand))]
        private string username = "NPUOPCUA";
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ConnectEndpointCommand))]
        private string password = "88493232";

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ConnectEndpointCommand))]
        private int selectedEndpointIndex = -1;

        [ObservableProperty]
        private bool isConnected = false;

        [ObservableProperty]
        private string connectButtonText = "连接端点";

        private Session? session;
        private Session? Session
        {
            get => session;
            set             {
                if (session != value)
                {
                    session = value;
                    IsConnected = session?.Connected ?? false;
                    ConnectButtonText = IsConnected ? "断开连接" : "连接端点";
                }
            }
        }

        private EndpointDescription? SelectedEndpointDescription => 
            EndpointsDescriptionList.Count > 0 && SelectedEndpointIndex >= 0
            ? EndpointsDescriptionList[SelectedEndpointIndex]
            : null;

        private bool CanConnectEndpoint() =>
            !string.IsNullOrWhiteSpace(Username) &&
            !string.IsNullOrWhiteSpace(Password) &&
                SelectedEndpointIndex >= 0;
        [RelayCommand(CanExecute = nameof(CanConnectEndpoint))]
        private void ConnectEndpoint()
        {
            // 检查连接是否存在，如果存在，解除订阅且断开连接
            if (Session != null && !Session.Disposed)
            {
                UAClientHelperAPI.Disconnect();
                Session = UAClientHelperAPI.Session;
            }
            else
            {
                try
                {
                    // KeepAliveNotification事件会在与服务器的会话期间定期发送保持活动信号时触发
                    // CertificateValidationNotification事件会在与服务器建立安全通信时验证服务器证书时触发
                    UAClientHelperAPI.KeepAliveNotification 
                        = new KeepAliveEventHandler(Notification_KeepAlive);
                    UAClientHelperAPI.CertificateValidationNotification 
                        = new CertificateValidationEventHandler(Notification_ServerCertificate); // 验证服务器证书

                    // 创建链接
                    UAClientHelperAPI.Connect(SelectedEndpointDescription, true, Username, Password).Wait();
                    // 提取会话对象对OPCUA会话进行直接交互
                    Session = UAClientHelperAPI.Session;

                    ShowInfoMessage?.Invoke("连接成功");

                    FindRootNodes();
                }
                catch (Exception ex)
                {
                    ShowErrorMessage?.Invoke("连接服务器失败：\n" + ex.Message);
                }
            }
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

        #region 获取节点信息

        #region 绑定树图

        private System.Windows.Forms.TreeView treeView;
        public System.Windows.Forms.TreeView TreeView
        {
            get => treeView;
            set
            {
                treeView = value;
                treeView.BeforeExpand += FindChildNodes;
                treeView.BeforeSelect += FindNodeInfo;
            }
        }
        #endregion

        #region 节点展开

        [RelayCommand]
        private void FindRootNodes()
        {
            TreeView.Nodes.Clear();
            try
            {
                // 获取根节点下所有引用
                // 对每个引用创建一个树形节点
                foreach (ReferenceDescription refDesc in UAClientHelperAPI.BrowseRoot())
                    TreeView.Nodes.Add(refDesc.DisplayName.ToString()).Tag = refDesc;
                
                // 添加空节点，便于展开后动态添加子节点
                foreach (TreeNode node in TreeView.Nodes)
                    node.Nodes.Add("");
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke(ex.Message);
            }
        }

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(CopyNodeIdStringCommand))]
        private ObservableCollection<NodeInfoStruct> nodeInfoCollection = new();

        private void FindNodeInfo(object sender, TreeViewCancelEventArgs e)
        {
            NodeInfoCollection.Clear();
            try
            {
                // 提取出所点击节点的引用类型
                ReferenceDescription refDesc = (ReferenceDescription)e.Node.Tag;
                // 从服务器读取指定节点的值
                Node node = UAClientHelperAPI.ReadNode(refDesc.NodeId.ToString());
                VariableNode variableNode = new VariableNode();

                NodeInfoCollection.Add(new NodeInfoStruct("Node Id", refDesc.NodeId.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Namespace Index", refDesc.NodeId.NamespaceIndex.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Identifier Type", refDesc.NodeId.IdType.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Identifier", refDesc.NodeId.Identifier.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Browse NodeIdString", refDesc.BrowseName.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Display NodeIdString", refDesc.DisplayName.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Node Class", refDesc.NodeClass.ToString()));
                NodeInfoCollection.Add(new NodeInfoStruct("Description", node.Description?.ToString() ?? "null"));

                // 判断引用的类型定义是否在本地命名空间中
                string typeDefinition = "";
                if ((NodeId)refDesc.TypeDefinition.NamespaceIndex == 0)
                    typeDefinition = refDesc.TypeDefinition.ToString();
                else
                    typeDefinition = "Struct/UDT: " + refDesc.TypeDefinition.ToString();

                NodeInfoCollection.Add(new NodeInfoStruct("Type Definition", typeDefinition));
                NodeInfoCollection.Add(new NodeInfoStruct("Write Mask", node.WriteMask.ToString())); // 可写属性掩码
                NodeInfoCollection.Add(new NodeInfoStruct("User Write Mask", node.UserWriteMask.ToString())); // 用户可写属性掩码

                // 判断是否为变量类型
                if (node.NodeClass == NodeClass.Variable)
                {
                    variableNode = (VariableNode)node.DataLock;
                    List<NodeId> nodeIds = new List<NodeId>();
                    List<string> displayNames = new List<string>();
                    List<ServiceResult> errors = new List<ServiceResult>();
                    NodeId nodeId = new NodeId(variableNode.DataType);
                    nodeIds.Add(nodeId);
                    Session.ReadDisplayName(nodeIds, out displayNames, out errors);
                    int valueRank = variableNode.ValueRank;
                    List<string> arrayDimension = new List<string>();

                    NodeInfoCollection.Add(new NodeInfoStruct("Data Type", displayNames[0])); // 数据类型
                    NodeInfoCollection.Add(new NodeInfoStruct("Value Rank", valueRank.ToString())); // 值的维度

                    // 判断数组维度
                    if (valueRank > 0)
                        for (int i = 0; i < valueRank; i++)
                            arrayDimension.Add(variableNode.ArrayDimensions.ElementAtOrDefault(i).ToString());
                    else
                        arrayDimension.Add("Scalar");

                    NodeInfoCollection.Add(new NodeInfoStruct("Array Dimensions", 
                        string.Join(", ", arrayDimension))); // 数组维度
                    NodeInfoCollection.Add(new NodeInfoStruct("Access Level",
                        variableNode.AccessLevel.ToString())); // 访问级别
                    NodeInfoCollection.Add(new NodeInfoStruct("User Access Level",
                        variableNode.UserAccessLevel.ToString())); // 用户访问级别
                    NodeInfoCollection.Add(new NodeInfoStruct("Minimum Sampling SubscriptionInterval",
                        variableNode.MinimumSamplingInterval.ToString())); // 最小采样间隔
                    NodeInfoCollection.Add(new NodeInfoStruct("Historizing", 
                        variableNode.Historizing.ToString())); // 是否历史化
                }
                SelectedNodeRefDesc = refDesc;
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke(ex.Message);
            }
            OnPropertyChanged(nameof(NodeInfoCollection));
        }

        private void FindChildNodes(object sender, TreeViewCancelEventArgs e)
        {
            ReferenceDescriptionCollection referenceDescriptionCollection;      //  引用类型列表
            ReferenceDescription refDesc = (ReferenceDescription)e.Node.Tag;    //  节点间引用关系
            e.Node.Nodes.Clear();
            try
            {
                referenceDescriptionCollection = UAClientHelperAPI.BrowseNode(refDesc);
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke(ex.Message);
                return;
            }

            foreach (ReferenceDescription tempRefDesc in referenceDescriptionCollection)
            {
                //  Notifier 是 OPC UA 中一种特殊的节点类型，用于向客户端推送数据变化、事件、状态等信息。
                if (tempRefDesc.ReferenceTypeId != ReferenceTypeIds.HasNotifier)
                    e.Node.Nodes.Add(tempRefDesc.DisplayName.ToString()).Tag = tempRefDesc;
                // 添加空节点，便于展开后动态添加子节点
                foreach (TreeNode node in e.Node.Nodes)
                    node.Nodes.Add("");
            }
        }

        private bool CanCopyNodeIdString() => NodeInfoCollection.Count >= 0;
        [RelayCommand(CanExecute = (nameof(CanCopyNodeIdString)))]
        private void CopyNodeIdString()
        {
            try
            {
                foreach (var nodeInfo in NodeInfoCollection)
                {
                    if (nodeInfo.Attribute.Equals("Node Id", StringComparison.Ordinal))
                    {
                        System.Windows.Clipboard.SetText(nodeInfo.Value.ToString());
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                ShowErrorMessage?.Invoke(ex.Message);
            }
        }

        #endregion

        #region 导出所选节点

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ExportSelectedNodeCommand))]
        private ReferenceDescription selectedNodeRefDesc;

        [ObservableProperty]
        private int exportProgressMaximum = 100;

        [ObservableProperty]
        private int exportProgressValue = 0;

        [ObservableProperty]
        private bool continueExport = false;

        private bool CanExportSelectedNode() => SelectedNodeRefDesc != null;
        [RelayCommand(CanExecute = (nameof(CanExportSelectedNode)))]
        private void ExportSelectedNode()
        {
            // open a save file dialog to save xml file
            SaveFileDialog dialog = new SaveFileDialog();
            dialog.Filter = "XML files (*.xml)|*.xml";
            dialog.Title = "Save all nodes to XML file";
            dialog.FileName = SelectedNodeRefDesc.ToString();
      
            if (dialog.ShowDialog() == DialogResult.OK)
            {
                XmlDocument xmlDoc = new XmlDocument();
                //加入XML的声明段落,<?xml version="1.0" encoding="gb2312"?>
                XmlDeclaration xmlDecl = xmlDoc.CreateXmlDeclaration("1.0", null, null);
                xmlDoc.AppendChild(xmlDecl);

                XmlElement xmlEle = xmlDoc.CreateElement(SelectedNodeRefDesc.ToString());
                xmlDoc.AppendChild(xmlEle);

                var childRefDescCollection = UAClientHelperAPI.BrowseNode(SelectedNodeRefDesc);
                ExportProgressMaximum = childRefDescCollection.Count;
                ExportProgressValue = 0;
                ContinueExport = true;
                
                Task.Run(() =>
                {
                    Parallel.ForEach(childRefDescCollection, (childRefDesc) =>
                    {
                        //Interlocked.Increment(ref ExportProgressValue);

                        if (childRefDesc.ReferenceTypeId != ReferenceTypeIds.HasNotifier)
                        {
                            Node childNode = UAClientHelperAPI.ReadNode(childRefDesc.NodeId.ToString());
                            XmlElement childXmlEle = xmlEle.OwnerDocument.CreateElement("ChildNode");

                            childXmlEle.SetAttribute("Node-Id", childRefDesc.NodeId.ToString());
                            childXmlEle.SetAttribute("Display-Name", childRefDesc.DisplayName.ToString());
                            childXmlEle.SetAttribute("Identifier-Type", childRefDesc.NodeId.IdType.ToString());

                            if (childNode.Description != null)
                                childXmlEle.SetAttribute("Description", childNode.Description.ToString());

                            xmlEle.AppendChild(childXmlEle);

                            Parallel.ForEach(UAClientHelperAPI.BrowseNode(SelectedNodeRefDesc),
                                    (grandchildNoderefDes) => ExpendNode(grandchildNoderefDes, ref childXmlEle));
                        }
                    });
                    ContinueExport = false;

                    xmlDoc.Save(dialog.FileName);
                }).ContinueWith(t => ShowInfoMessage?.Invoke("导出节点信息结束"));

                var result = MessageBox.Show("正在导出节点 " + SelectedNodeRefDesc.ToString(), "导出节点信息", MessageBoxButton.OKCancel, MessageBoxImage.Exclamation);
                ContinueExport = result != MessageBoxResult.Cancel;
            }

        }

        private void ExpendNode(in ReferenceDescription parentRefDesc, ref XmlElement parentXmlEle)
        {
            foreach (ReferenceDescription childRefDesc in UAClientHelperAPI.BrowseNode(parentRefDesc))
            {
                if (childRefDesc.ReferenceTypeId != ReferenceTypeIds.HasNotifier)
                {
                    if (!ContinueExport)
                        return;

                    Node childNode = UAClientHelperAPI.ReadNode(childRefDesc.NodeId.ToString());
                    XmlElement childXmlEle = parentXmlEle.OwnerDocument.CreateElement("ChildNode");

                    childXmlEle.SetAttribute("Node-Id", childRefDesc.NodeId.ToString());
                    childXmlEle.SetAttribute("Display-Name", childRefDesc.DisplayName.ToString());
                    childXmlEle.SetAttribute("Identifier-Type", childRefDesc.NodeId.IdType.ToString());

                    if (childNode.Description != null)
                        childXmlEle.SetAttribute("Description", childNode.Description.ToString());

                    parentXmlEle.AppendChild(childXmlEle);
                    Debug.WriteLine("find node: " + childRefDesc.DisplayName.ToString());

                    ExpendNode(childRefDesc, ref childXmlEle);
                }
            }
        }
        #endregion

        #endregion

        #region 节点读取

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(AddReadNodeCommand))]
        private string addedReadNodeIdString = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ReadNodeValuesCommand))]
        private ObservableCollection<NodeViewModel> readNodeCollection = new();

        private bool CanAddReadNode() => !string.IsNullOrWhiteSpace(AddedReadNodeIdString);
        [RelayCommand(CanExecute = nameof(CanAddReadNode))]
        private void AddReadNode()
        {
            ReadNodeCollection.Add(new NodeViewModel() { NodeIdString = AddedReadNodeIdString });
            AddedReadNodeIdString = string.Empty; // 清空输入框
            
            OnPropertyChanged(nameof(ReadNodeCollection));
        }

        [RelayCommand]
        private void ClearReadNodeCollection() => ReadNodeCollection.Clear();

        private bool CanReadNodeCollection() => ReadNodeCollection.Count > 0;
        [RelayCommand]
        private void ReadNodeValues()
        {
            foreach(var nodeValueStruct in ReadNodeCollection)
            {
                if (!GetArrayInformation(
                    Session,
                    nodeValueStruct.NodeIdString,
                    out VariableNode variableNode,
                    out BuiltInType arraydataType,
                    out NodeId dataTypeId,
                    out uint arraySize,
                    out int valueRank))
                {
                    ShowErrorMessage?.Invoke($"获取节点信息失败：{nodeValueStruct.NodeIdString}");
                    return;
                }
                   
                List<string> nodeIdStrings = new List<string>() { nodeValueStruct.NodeIdString };
                List<string> values = new List<string>();
                try
                {
                    values = UAClientHelperAPI.ReadValues(nodeIdStrings);
                    if (valueRank == ValueRanks.Scalar)
                    {
                        nodeValueStruct.Value = values.ElementAt<string>(0);// LINQ方法访问首位元素
                    }
                    else // 矩阵类型
                    {
                        string[] matrixValues = new string[arraySize];
                        // 将字符串类型的节点值按照 '\0' 分割成多个字符串
                        matrixValues = values.ElementAt<string>(0).Split('\0');
                        // arraySize 行和 3 列，存储该元素在矩阵中的索引、值和数据类型
                        string[,] matrixArray = new string[arraySize, 3];
                        GetMatrixIndeces(variableNode, arraySize, out string[] matrixIndexArray);
                        for (int j = 0; j < arraySize; j++)
                        {
                            matrixArray[j, 0] = matrixIndexArray[j];
                            matrixArray[j, 1] = matrixValues[j];
                            matrixArray[j, 2] = arraydataType.ToString();
                        }
                        if (valueRank == ValueRanks.OneDimension)
                        {
                            nodeValueStruct.Value = values.ElementAt<string>(0).Replace("\0", ";");
                        }
                        else
                        {
                            nodeValueStruct.Value = "矩阵数据类型, 点击查看";
                            nodeValueStruct.Tag = matrixArray;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ShowErrorMessage?.Invoke($"读取节点 {nodeValueStruct.NodeIdString} 失败: {ex.Message}");
                }
            }
            OnPropertyChanged(nameof(ReadNodeCollection));
        }

        #region 矩阵类型数据显示处理

        [ObservableProperty]
        private ObservableCollection<MatrixViewModel> matrixElementCollection = new();

        private NodeViewModel selectedReadNode = new NodeViewModel();
        public NodeViewModel SelectedReadNode
        {
            get => selectedReadNode;
            set
            {
                if (selectedReadNode != value)
                {
                    selectedReadNode = value;
                    OnPropertyChanged(nameof(SelectedReadNode));
                    // 清空矩阵元素集合
                    MatrixElementCollection.Clear();

                    if (selectedReadNode == null)
                        return;

                    if (selectedReadNode.Tag is not string[,] matrixArray)
                        return;

                    for (int i = 0; i < matrixArray.GetLength(0); i++)
                        MatrixElementCollection.Add(new MatrixViewModel
                        {
                            Index = matrixArray[i, 0],
                            Value = matrixArray[i, 1],
                            DataType = matrixArray[i, 2]
                        });
                    OnPropertyChanged(nameof(MatrixElementCollection));
                }
            }
        }

        #endregion

        #region 解析节点数据信息
        /// <summary>
        /// 获取节点的数组信息
        /// </summary>
        /// <param name="session"></param>
        /// <param name="nodeId">节点ID</param>
        /// <param name="variableNode"></param>
        /// <param name="dataType"></param>
        /// <param name="dataTypeId">数据类型</param>
        /// <param name="arraylength">数组长度</param>
        /// <param name="valueRank">数据维度</param>
        /// <returns></returns>
        public static bool GetArrayInformation(Session session, NodeId nodeId, out VariableNode variableNode, out BuiltInType dataType, out NodeId dataTypeId, out uint arraylength, out int valueRank)
        {
            arraylength = 0;
            Node node = null;
            variableNode = null;
            dataType = BuiltInType.Null; // OPC UA定义的一种枚举类型,表示OPC UA中的基本数据类型
            dataTypeId = null;
            valueRank = 0;

            try
            {
                node = session.ReadNode(nodeId);
            }
            catch (ServiceResultException ex)
            {
                if (node != null)
                {
                    ShowErrorMessage?.Invoke("读取节点的值失败：\n" + ex.Message + "\n" + nodeId);
                    return false;
                }
            }
            if (node != null)
            {
                variableNode = node.DataLock as VariableNode;
                if (variableNode == null)
                {
                    ShowErrorMessage?.Invoke("读取的节点不是变量类型，请检查节点ID");
                    return false;
                }

                dataType = TypeInfo.GetBuiltInType(variableNode.DataType);// 获取节点的数据类型
                dataTypeId = variableNode.DataType;
                if (dataType == BuiltInType.Null)
                {
                    try
                    {
                        // 获取父节点的数据类型
                        dataTypeId = GetParentDataType(dataTypeId, session);
                        dataType = TypeInfo.GetBuiltInType(dataTypeId);
                        if (dataType == BuiltInType.Null) // 确保输入的节点ID不是结构体类型
                        {
                            ShowErrorMessage?.Invoke("输入的节点ID可能是结构体类型，暂不支持");
                            return false;
                        }
                    }
                    catch
                    {
                        ShowErrorMessage?.Invoke("该节点ID的数据类型不可转换，可能是结构体类型，暂不支持读取");
                        return false;
                    }
                }
                valueRank = variableNode.ValueRank;

                // 检查是否为矩阵类型
                if (valueRank > ValueRanks.OneDimension)
                {
                    arraylength = 1;
                    for (int i = 0; i < valueRank; i++)
                    {
                        // ElementAtOrDefault：LINQ方法，用于获取序列中指定索引处的元素
                        // ArrayDimensions：节点每个维度的长度
                        arraylength *= variableNode.ArrayDimensions.ElementAtOrDefault(i);
                    }
                }
                else //为数组
                {
                    arraylength = variableNode.ArrayDimensions.ElementAtOrDefault(0);
                }
            }

            return true;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="variableNode"></param>
        /// <param name="arraySize"></param>
        /// <param name="matrixIndexArray">数组包含了矩阵中每个元素的索引值，可用于在OPCUA服务器上读取和写入这些元素的值</param>
        public static void GetMatrixIndeces(VariableNode variableNode, uint arraySize, out string[] matrixIndexArray)
        {
            matrixIndexArray = new string[arraySize];

            //将一维数组转换为多维，求其索引值即每个元素的坐标
            for (int i = 0; i < arraySize; i++)//一维数组中第i个元素的索引值
            {
                List<long> indexes = new List<long>();
                long remainder = i;

                //算出每一维度上的索引值，并将其加入到indexes数组中
                for (int j = variableNode.ArrayDimensions.Count - 1; j >= 0; j--)//取第j-1个维度，例如[3,2,4]的第1个维度
                {
                    uint dimension = variableNode.ArrayDimensions[j];//每一维度大小，例如第一个维度大小为3
                    indexes.Insert(0, remainder % dimension);
                    remainder /= dimension;
                }
                String matrixIndex = "[" + String.Join("][", indexes) + "]";
                matrixIndexArray[i] = matrixIndex;
            }
        }

        /// <summary>
        /// 获取节点的父数据类型。
        /// </summary>
        /// <param name="nodeId"></param>
        /// <param name="theSessionToBrowseIn"></param>
        /// <returns></returns>
        public static NodeId GetParentDataType(NodeId nodeId, Session theSessionToBrowseIn)
        {
            ReferenceDescriptionCollection referenceDescriptionCollection;
            byte[] continuationPoint;
            theSessionToBrowseIn.Browse(null, null, nodeId, 1, BrowseDirection.Inverse, ReferenceTypeIds.HasSubtype, true, 0, out continuationPoint, out referenceDescriptionCollection);
            NodeId nodeIdParentDataType = (NodeId)referenceDescriptionCollection[0].NodeId;

            if (nodeIdParentDataType.NamespaceIndex != 0)
            {
                nodeIdParentDataType = GetParentDataType(nodeIdParentDataType, theSessionToBrowseIn);
            }

            return nodeIdParentDataType;
        }
        #endregion

        #endregion

        #region 监测节点

        #region 工作路径
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(MonitorNodeCollectionCommand))]
        private string workpath = "D:\\";

        [RelayCommand]
        private void SelectWorkPath()
        {
            // 打开文件夹选择对话框
            var dialog = new CommonOpenFileDialog()
            {
                IsFolderPicker = true,
                DefaultDirectory = Workpath,
                Title = "选择工作路径",
                Multiselect = false,
            };
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                Workpath = dialog.FileName ?? Workpath;
            }
        }
        #endregion

        #region Dewesoft数采联动

        private DEWESoft.AppClass DEWEApp;

        private bool withDewesoft = false;
        public bool WithDewesoft
        {
            get => withDewesoft;
            set
            {
                if (withDewesoft != value)
                {
                    withDewesoft = value;
                    if (value)
                    {
                        ShowInfoMessage?.Invoke("请在启动Dewesoft并设置好所有参数后点击确定");
                        try
                        {
                            DEWEApp = new DEWESoft.AppClass();
                            DEWEApp.Init();
                            DEWEApp.Enabled = true;
                            DEWEApp.Start();
                        }
                        catch (Exception ex)
                        {
                            ShowErrorMessage?.Invoke($"Dewesoft接口初始化失败: {ex.Message}");
                            DEWEApp = null;
                            withDewesoft = false;
                        }
                    }
                    else
                    {
                        try
                        {
                            DEWEApp = null;
                        }
                        catch (Exception ex)
                        {
                            ShowErrorMessage?.Invoke(ex.Message);
                        }
                    }
                    OnPropertyChanged(nameof(WithDewesoft));
                }
            }
        }

        #endregion

        #region 增/删监测的节点
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(AddMonitoredNodeCommand))]
        private string addedMonitoredNode = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(MonitorNodeCollectionCommand))]
        private ObservableCollection<string> monitoredNodeCollection = new();

        private bool CanAddMonitoredNode() => !string.IsNullOrWhiteSpace(AddedMonitoredNode);
        [RelayCommand(CanExecute = (nameof(CanAddMonitoredNode)))]
        private void AddMonitoredNode()
        {
            if (!MonitoredNodeCollection.Contains(AddedMonitoredNode))
                MonitoredNodeCollection.Add(AddedMonitoredNode);

            AddedMonitoredNode = string.Empty; // 清空输入框       
        }

        [RelayCommand]
        private void ClearMonitoredNode() => MonitoredNodeCollection.Clear();

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(RemoveMonitoredNodeCommand))]
        private int selectedMonitoredNodeIndex = -1;

        private bool CanRemoveMonitoredNode() => SelectedMonitoredNodeIndex >= 0;
        [RelayCommand(CanExecute = (nameof(CanRemoveMonitoredNode)))]
        private void RemoveMonitoredNode()
        {
            MonitoredNodeCollection.RemoveAt(SelectedMonitoredNodeIndex);
            SelectedMonitoredNodeIndex = -1; // 清空选中索引
        }

        [RelayCommand]
        private void ExportMonitoredNodeCollection()
        {
            // 打开文件保存对话框
            var dialog = new CommonSaveFileDialog()
            {
                DefaultExtension = "txt",
                Filters = { new CommonFileDialogFilter("文本文件", "*.txt") },
                Title = "导出监测节点列表",
            };
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                try
                {
                    File.WriteAllLines(dialog.FileName, MonitoredNodeCollection);
                    ShowInfoMessage?.Invoke("监测节点列表已导出");
                }
                catch (Exception ex)
                {
                    ShowErrorMessage?.Invoke($"导出失败: {ex.Message}");
                }
            }
        }

        [RelayCommand]
        private void ImportMonitoredNodeCollection()
        {
            // 打开文件选择对话框
            var dialog = new CommonOpenFileDialog()
            {
                IsFolderPicker = false,
                DefaultDirectory = Workpath,
                Title = "导入监测节点列表",
                Multiselect = false,
                Filters = { new CommonFileDialogFilter("文本文件", "*.txt") },
            };
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                try
                {
                    string[] lines = File.ReadAllLines(dialog.FileName);
                    foreach (string line in lines)
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                            MonitoredNodeCollection.Add(line.Trim());
                    }
                    ShowInfoMessage?.Invoke("监测节点列表已导入");
                }
                catch (Exception ex)
                {
                    ShowErrorMessage?.Invoke($"导入失败: {ex.Message}");
                }
            }
        }

        #endregion

        #region 监测节点
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(MonitorNodeCollectionCommand))]
        private int subscriptionInterval = 1000;

        private bool isMonitoring = false;
        public bool IsMonitoring
        {
            get => isMonitoring;
            set
            {
                if (isMonitoring != value)
                {
                    isMonitoring = value;
                    MonitorButtonText = value ? "停止采集" : "开始采集";
                    OnPropertyChanged(nameof(IsMonitoring));
                }
            }
        }

        [ObservableProperty]
        private string monitorButtonText = "开始采集";

        private List<UAMonClient> UAMonClientList;

        private bool CanMonitorNodeCollection() =>
            MonitoredNodeCollection.Count > 0
         && !string.IsNullOrWhiteSpace(Workpath)
         && SubscriptionInterval > 0;

        [RelayCommand]
        private void MonitorNodeCollection()
        {
            if (IsMonitoring)
            {
                Parallel.ForEach(UAMonClientList, monClient => monClient.Monitor());
                Parallel.ForEach(UAMonClientList, monClient => monClient.Connect());
                DEWEApp?.StopStoring();

                UAMonClient.Stopwatch?.Stop();

                UAMonClientList.Clear();
                UAMonClientList = null;

                IsMonitoring = false;
            }
            else
            {
                // 在工作路径下创建文件夹，命名为当前时间
                string folderPath = Path.Combine(Workpath, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                if (!Directory.Exists(folderPath))
                    Directory.CreateDirectory(folderPath);

                UAMonClient.Username = Username;
                UAMonClient.Password = Password;
                UAMonClient.EndpointDescription = SelectedEndpointDescription;

                UAMonClient.ShowErrorMessage = ShowErrorMessage;
                UAMonClient.ShowInfoMessage = ShowInfoMessage;

                UAMonClient.SubscriptionInterval = SubscriptionInterval;
                UAMonClient.Workpath = folderPath;


                UAMonClientList = new List<UAMonClient>();
                foreach (string nodeIdString in MonitoredNodeCollection)
                    UAMonClientList.Add(new UAMonClient(nodeIdString));

                Parallel.ForEach(UAMonClientList, monClient => monClient.Connect());

                if (WithDewesoft)
                {
                    DEWEApp?.Start();
                    ShowInfoMessage?.Invoke("请确认Dewesoft在正常监测后点击确认（不要点采集）");
                }

                UAMonClient.Stopwatch = new Stopwatch();
                UAMonClient.Stopwatch.Start();

                Parallel.ForEach(UAMonClientList, monClient => monClient.Monitor());

                DEWEApp?.StartStoring(Path.Combine(folderPath, $"{UAMonClient.Stopwatch.ElapsedMilliseconds}.dxd"));

                IsMonitoring = true;
            }
        }
        #endregion

        #endregion

        #region 常用节点
        [ObservableProperty]
        private ObservableCollection<NodeViewModel> commonNodeCollection = new();

        private void ImportCommonNodeCollection(string csvFile = "")
        {
            if (string.IsNullOrWhiteSpace(csvFile))
                // 默认路径为应用程序目录下的 CommonNodes.csv
                csvFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CommonNodes.csv");

            // 检查文件是否存在
            if (!File.Exists(csvFile))
                return;

            using (StreamReader reader = new StreamReader(csvFile))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] parts = line.Split(' ');
                    if (parts.Length >= 2)
                    {
                        string nodeName = parts[0].Trim();
                        string nodeIdString = parts[1].Trim();
                        CommonNodeCollection.Add(new NodeViewModel() { NodeName = nodeName, NodeIdString = nodeIdString });
                    }
                }
                reader.Close();
            }
        }

        private void ExportCommonNodeCollection(string csvFile = "")
        {
            if (string.IsNullOrWhiteSpace(csvFile))
            {
                // 默认路径为应用程序目录下的 CommonNodes.csv
                csvFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CommonNodes.csv");
            }
            using (StreamWriter writer = new StreamWriter(csvFile))
            {
                foreach (var node in CommonNodeCollection)
                {
                    writer.WriteLine($"{node.NodeName}, {node.NodeIdString}");
                }
                writer.Close();
            }

        }

        #endregion

        #region 硬件负载
        [ObservableProperty]
        private string usageOfCPU;
        [ObservableProperty]
        private string usageOfMemery;

        private void UpdateHardwareUsage()
        {
            uint pers = HardwareUsage.GetUsedMemoryPersentage();
            UsageOfMemery = $"{pers}%";
            if (pers >= 80)
                ShowInfoMessage?.Invoke("内存即将不足，存在溢出风险，如正在采集请尽快点击停止采集以写入数据");
            if (pers >= 90)
                ShowErrorMessage?.Invoke("内存即将溢出，无法继续采集数据");
        }
        #endregion
    }
}
