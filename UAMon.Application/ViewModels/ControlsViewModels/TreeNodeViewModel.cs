using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Controls;

namespace UAMon.Application.ViewModels.ControlsViewModels
{
    public class TreeNodeViewModel : INotifyPropertyChanged
    {
        public TreeNodeViewModel(in string name, in object? tag = null)
        {
            Name = name;
            Tag = tag;
        }

        public object? Tag { get; set; } = null;

        private string _name = string.Empty;
        public string Name
        {
            get { return _name; }
            set
            {
                if (_name != value)
                {
                    _name = value;
                    OnPropertyChanged(nameof(Name));
                }
            }
        }

        private ObservableCollection<TreeNodeViewModel> _childNodes = new ();
        public ObservableCollection<TreeNodeViewModel> ChildNodes
        {
            get { return _childNodes; }
            set
            {
                if (_childNodes != value)
                {
                    _childNodes = value;
                    OnPropertyChanged(nameof(ChildNodes));
                }
            }
        }

        public override string ToString() => Name;

        #region 添加子节点

        public void Add(in TreeNodeViewModel childNode)
        {
            ChildNodes.Add(childNode);
        }

        public void Add(in IEnumerable<TreeNodeViewModel> childNodes)
        {
            foreach (var node in childNodes)
                ChildNodes.Add(node);
        }

        public void Add(in string chilNodeName)
        {
            ChildNodes.Add(new TreeNodeViewModel(chilNodeName));
        }

        public void Add(in IEnumerable<string> chilNodeNames)
        {
            foreach (var name in chilNodeNames)
                ChildNodes.Add(new TreeNodeViewModel(name));
        }

        public void Clear()
        {
            ChildNodes?.Clear();
        }

        #endregion

        #region INotifyPropertyChanged接口实现

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion
    }
}
