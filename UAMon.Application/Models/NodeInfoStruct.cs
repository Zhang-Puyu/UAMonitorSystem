using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace UAMon.Application.Models
{
    public struct NodeInfoStruct
    {
        public NodeInfoStruct(string attribute, string value)
        {
            Attribute = attribute;
            Value = value;
        }

        public string Attribute { get; set; }
        public string Value { get; set; }

        public override readonly string ToString() => $"{Attribute}: {Value}";
    }
}
