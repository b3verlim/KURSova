using System.Collections.Generic;

namespace Universsity.Core
{
    public class MetaClass
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string DbName { get; set; }
        public List<MetaAttribute> Attributes { get; set; } = new();
    }

    public class MetaAttribute
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string DataType { get; set; }
        public int? RefClassId { get; set; }
        public string ColumnName => $"attr_{Id}";
    }

    public class DynamicObject
    {
        public int Id { get; set; }
        public int RowVersion { get; set; } = 1; 
        public Dictionary<string, object> DisplayValues { get; set; } = new(); 
        public Dictionary<string, object> RawValues { get; set; } = new();
    }

    public class RevisionRecord
    {
        public int Id { get; set; }
        public string TargetDb { get; set; }
        public string TargetTable { get; set; }
        public int? RecordId { get; set; }
        public string ActionType { get; set; }     
        public string PayloadJson { get; set; }    
        public int Version { get; set; }           
        public int CreatedByLayer { get; set; }    
        public DateTime CreatedAt { get; set; }
        public string StatusText => Version == 0 ? "0 (Ожидает проверки)" : $"v.{Version} (Подтверждена)";
    }

}
