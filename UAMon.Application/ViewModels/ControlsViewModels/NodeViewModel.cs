using System.ComponentModel;

namespace UAMon.Application.ViewModels.ControlsViewModels
{
    public class NodeViewModel : INotifyPropertyChanged
    {
        private string _nodeIdString = string.Empty;
        public string NodeIdString
        {
            get { return _nodeIdString; }
            set
            {
                if (_nodeIdString != value)
                {
                    _nodeIdString = value;
                    OnPropertyChanged(nameof(NodeIdString));
                }
            }
        }

        private string _nodename = string.Empty;
        public string NodeName
        {
            get { return _nodename; }
            set
            {
                if (_nodename != value)
                {
                    _nodename = value;
                    OnPropertyChanged(nameof(NodeName));
                }
            }
        }

        private string _value = string.Empty;
        public string Value
        {
            get { return _value; }
            set
            {
                if (_value != value)
                {
                    _value = value;
                    OnPropertyChanged(nameof(Value));
                }
            }
        }

        public object? Tag { get; set; } = null;

        #region INotifyPropertyChanged接口实现

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion
    }
}
