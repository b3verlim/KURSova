using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Universsity.Core
{
    public class MetaDataService
    {
        private readonly DbConnectionFactory _factory = new();
        public List<MetaClass> Classes { get; private set; } = new();

        public void LoadMetadata()
        {
            Classes.Clear();
            using var conn = _factory.CreateConnection("db_metadata");

            using (var cmd = new NpgsqlCommand("SELECT id, name, version, db_name FROM classes ORDER BY id", conn))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    Classes.Add(new MetaClass
                    {
                        Id = reader.GetInt32(0),
                        Name = reader.GetString(1),
                        Version = reader.GetString(2),
                        DbName = reader.GetString(3)
                    });
                }
            }
            string sqlAttrs = @"
                SELECT ca.id_class, a.id, a.name, a.data_type, a.ref_class_id
                FROM class_attrs ca
                JOIN attributes a ON ca.id_attr = a.id
                ORDER BY a.id";
            using (var cmd = new NpgsqlCommand(sqlAttrs, conn))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    int classId = reader.GetInt32(0);
                    var targetClass = Classes.FirstOrDefault(c => c.Id == classId);
                    targetClass?.Attributes.Add(new MetaAttribute
                    {
                        Id = reader.GetInt32(1),
                        Name = reader.GetString(2),
                        DataType = reader.GetString(3),
                        RefClassId = reader.IsDBNull(4) ? null : reader.GetInt32(4)
                    });
                }
            }

        }

        public List<DynamicObject> GetObjects(MetaClass metaClass)
        {
            var result = new List<DynamicObject>();
            var columns = new List<string> { "id", "row_version" };
            columns.AddRange(metaClass.Attributes.Select(a => a.ColumnName));

            string sql = $"SELECT {string.Join(", ", columns)} FROM object_{metaClass.Id} ORDER BY id";

            using var conn = _factory.CreateConnection(metaClass.DbName);
            using var cmd = new NpgsqlCommand(sql, conn);
            using var reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                var obj = new DynamicObject
                {
                    Id = reader.GetInt32(0),
                    RowVersion = reader.GetInt32(1)
                };

                for (int i = 0; i < metaClass.Attributes.Count; i++)
                {
                    var attr = metaClass.Attributes[i];
                    object rawValue = reader.IsDBNull(i + 2) ? null : reader.GetValue(i + 2);
                    obj.RawValues[attr.ColumnName] = rawValue;

                    if (attr.RefClassId.HasValue && rawValue is int[] refIds)
                        obj.DisplayValues[attr.ColumnName] = ResolveReferences(attr.RefClassId.Value, refIds);
                    else if (attr.RefClassId.HasValue && rawValue is int refId)
                        obj.DisplayValues[attr.ColumnName] = ResolveReference(attr.RefClassId.Value, refId);
                    
                    else
                        obj.DisplayValues[attr.ColumnName] = rawValue ?? "";
                }
                result.Add(obj);
            }
            return result;
        }
        public void AddObject(MetaClass metaClass, Dictionary<string, object> values)
        {
            var colNames = metaClass.Attributes.Select(a => a.ColumnName).ToList();
            var paramNames = metaClass.Attributes.Select(a => $"@{a.ColumnName}").ToList();

            string sql = $"INSERT INTO object_{metaClass.Id} ({string.Join(", ", colNames)}) VALUES ({string.Join(", ", paramNames)})";

            using var conn = _factory.CreateConnection(metaClass.DbName);
            using var cmd = new NpgsqlCommand(sql, conn);

            foreach (var attr in metaClass.Attributes)
            {
                object val = values.ContainsKey(attr.ColumnName) ? values[attr.ColumnName] : DBNull.Value;
                cmd.Parameters.AddWithValue(attr.ColumnName, val ?? DBNull.Value);
            }

            cmd.ExecuteNonQuery();
        }
        public void UpdateObject(MetaClass metaClass, int id, int expectedRowVersion, Dictionary<string, object> values)
        {
            var setClauses = metaClass.Attributes.Select(a => $"{a.ColumnName} = @{a.ColumnName}").ToList();
            setClauses.Add("row_version = row_version + 1"); 

            string sql = $"UPDATE object_{metaClass.Id} SET {string.Join(", ", setClauses)} WHERE id = @id AND row_version = @expected_version";

            using var conn = _factory.CreateConnection(metaClass.DbName);
            using var cmd = new NpgsqlCommand(sql, conn);

            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("expected_version", expectedRowVersion);

            foreach (var attr in metaClass.Attributes)
            {
                object val = values.ContainsKey(attr.ColumnName) ? values[attr.ColumnName] : DBNull.Value;
                cmd.Parameters.AddWithValue(attr.ColumnName, val ?? DBNull.Value);
            }

            int affectedRows = cmd.ExecuteNonQuery();

            
            if (affectedRows == 0)
            {
                throw new InvalidOperationException(
                    "КОНФЛИКТ ВЕРСИЙ: Эта запись была изменена или удалена другим пользователем пока вы её редактировали.\n\nОбновите таблицу и повторите попытку.");
            }
        }

        public void DeleteObject(MetaClass targetClass, int objectId)
        {
            
            foreach (var otherClass in Classes)
            {
                foreach (var attr in otherClass.Attributes.Where(a => a.RefClassId == targetClass.Id))
                {
                    using var checkConn = _factory.CreateConnection(otherClass.DbName);
                    string checkSql = attr.DataType == "int[]"
                        ? $"SELECT COUNT(*) FROM object_{otherClass.Id} WHERE @targetId = ANY({attr.ColumnName})"
                        : $"SELECT COUNT(*) FROM object_{otherClass.Id} WHERE {attr.ColumnName} = @targetId";

                    using var checkCmd = new NpgsqlCommand(checkSql, checkConn);
                    checkCmd.Parameters.AddWithValue("targetId", objectId);

                    long usageCount = (long)checkCmd.ExecuteScalar();
                    if (usageCount > 0)
                    {
                        throw new InvalidOperationException(
                            $"КОНФЛИКТ ЦЕЛОСТНОСТИ: Невозможно удалить запись, так как она используется в разделе «{otherClass.Name}» (БД: {otherClass.DbName}, найдено связей: {usageCount}).\n\nСначала отвяжите её там.");
                    }
                }
            }

            
            using var delConn = _factory.CreateConnection(targetClass.DbName);
            string delSql = $"DELETE FROM object_{targetClass.Id} WHERE id = @id";
            using var delCmd = new NpgsqlCommand(delSql, delConn);
            delCmd.Parameters.AddWithValue("id", objectId);
            delCmd.ExecuteNonQuery();
        }

        private string ResolveReference(int refClassId, int id)
        {
            var refClass = Classes.FirstOrDefault(c => c.Id == refClassId);
            if (refClass == null) return $"ID {id}";
            using var conn = _factory.CreateConnection(refClass.DbName);
            using var cmd = new NpgsqlCommand($"SELECT attr_1 FROM object_{refClass.Id} WHERE id = @id", conn);
            cmd.Parameters.AddWithValue("id", id);
            var value = cmd.ExecuteScalar();
            return value == null || value == DBNull.Value ? $"ID {id}" : value.ToString();
        }

        private string ResolveReferences(int refClassId, int[] ids)
        {
            if (ids == null || ids.Length == 0) return "";

            var refClass = Classes.FirstOrDefault(c => c.Id == refClassId);
            if (refClass == null) return string.Join(", ", ids);

            var names = new List<string>();
            string sql = $"SELECT attr_1 FROM object_{refClass.Id} WHERE id = ANY(@ids)";

            using var conn = _factory.CreateConnection(refClass.DbName);
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("ids", ids);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return string.Join(", ", names);
        }

        public string SaveChangesByLayer(int currentLayer, MetaClass metaClass, string actionType, int? recordId, int expectedRowVersion, Dictionary<string, object> values)
        {
            string targetTable = $"object_{metaClass.Id}";
            string jsonPayload = JsonSerializer.Serialize(values);

            if (currentLayer == 3)
            {
                InsertRevisionLog(metaClass.DbName, targetTable, recordId, actionType, jsonPayload, version: 0, createdByLayer: 3);
                return "Ревизия создана со статусом 0 (Не подтверждена). Ожидается проверка верхним уровнем.";
            }

            int newRecordId = ApplyDataChange(metaClass, actionType, recordId, expectedRowVersion, values);
            int nextConfirmedVersion = GetNextConfirmedVersion(metaClass.DbName, targetTable, newRecordId);

            InsertRevisionLog(metaClass.DbName, targetTable, newRecordId, actionType, jsonPayload, version: nextConfirmedVersion, createdByLayer: currentLayer);
            return $"Изменения применены напрямую (Слой {currentLayer}). Зафиксирована версия ревизии: {nextConfirmedVersion}.";
        }

        public void ApproveRevision(int approverLayer, RevisionRecord rev, Dictionary<string, object> editedValues = null)
        {
            if (approverLayer == 3)
                throw new InvalidOperationException("Нижний слой (Слой 3) не имеет прав на подтверждение ревизий.");

            if (rev.Version > 0)
                throw new InvalidOperationException("Эта ревизия уже подтверждена.");

            var metaClass = Classes.FirstOrDefault(c => $"object_{c.Id}" == rev.TargetTable && c.DbName == rev.TargetDb);
            if (metaClass == null)
                throw new InvalidOperationException($"Не найден класс для таблицы {rev.TargetTable} в {rev.TargetDb}.");

            Dictionary<string, object> finalValues = editedValues ?? DeserializePayload(metaClass, rev.PayloadJson);
            int currentRowVersion = rev.RecordId.HasValue ? GetCurrentRowVersion(metaClass, rev.RecordId.Value) : 1;

            int affectedId = ApplyDataChange(metaClass, rev.ActionType, rev.RecordId, currentRowVersion, finalValues);
            int confirmedVersion = GetNextConfirmedVersion(rev.TargetDb, rev.TargetTable, affectedId);

            using var conn = _factory.CreateConnection("db_metadata");
            string sql = @"
                UPDATE objects 
                SET version = @ver, record_id = @recId, payload = @payload::jsonb 
                WHERE id = @revId";

            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("ver", confirmedVersion);
            cmd.Parameters.AddWithValue("recId", affectedId);
            cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(finalValues));
            cmd.Parameters.AddWithValue("revId", rev.Id);
            cmd.ExecuteNonQuery();
        }

        public List<RevisionRecord> GetRevisions()
        {
            var list = new List<RevisionRecord>();
            using var conn = _factory.CreateConnection("db_metadata");
            string sql = @"
                SELECT id, target_db, target_table, record_id, action_type, payload::text, version, created_by_layer, created_at
                FROM objects
                ORDER BY id DESC";

            using var cmd = new NpgsqlCommand(sql, conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RevisionRecord
                {
                    Id = reader.GetInt32(0),
                    TargetDb = reader.GetString(1),
                    TargetTable = reader.GetString(2),
                    RecordId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    ActionType = reader.GetString(4),
                    PayloadJson = reader.GetString(5),
                    Version = reader.GetInt32(6),
                    CreatedByLayer = reader.GetInt32(7),
                    CreatedAt = reader.GetDateTime(8)
                });
            }
            return list;
        }

        public void AddAttributeAsGP(int targetClassId, string attrName, string dataType)
        {
            var targetClass = Classes.FirstOrDefault(c => c.Id == targetClassId)
                ?? throw new InvalidOperationException("Класс не найден.");

            int newAttrId;
            using (var metaConn = _factory.CreateConnection("db_metadata"))
            {
                using (var cmd = new NpgsqlCommand("INSERT INTO attributes (name, data_type) VALUES (@name, @type) RETURNING id", metaConn))
                {
                    cmd.Parameters.AddWithValue("name", attrName);
                    cmd.Parameters.AddWithValue("type", dataType);
                    newAttrId = (int)cmd.ExecuteScalar();
                }

                using (var cmd = new NpgsqlCommand("INSERT INTO class_attrs (id_class, id_attr) VALUES (@cid, @aid)", metaConn))
                {
                    cmd.Parameters.AddWithValue("cid", targetClassId);
                    cmd.Parameters.AddWithValue("aid", newAttrId);
                    cmd.ExecuteNonQuery();
                }
            }

            string pgType = dataType == "int" ? "INT" : (dataType == "int[]" ? "INT[]" : "VARCHAR(255)");
            string[] workerDatabases = { "db_deanery", "db_department", "db_rectorate", "db_ministry" };

            foreach (string dbName in workerDatabases)
            {
                using var targetConn = _factory.CreateConnection(dbName);
                using var alterCmd = new NpgsqlCommand($"ALTER TABLE object_{targetClass.Id} ADD COLUMN IF NOT EXISTS attr_{newAttrId} {pgType}", targetConn);
                alterCmd.ExecuteNonQuery();
            }

            // Фиксируем изменение схемы в журнале ревизий от имени ГП (Слой 1)
            string payload = JsonSerializer.Serialize(new { ClassId = targetClassId, AttributeId = newAttrId, Name = attrName, DataType = dataType, AppliedTo = workerDatabases });
            int ver = GetNextConfirmedVersion("db_metadata", "class_attrs", newAttrId);
            InsertRevisionLog("db_metadata", "class_attrs", newAttrId, "META_ADD_ATTR", payload, ver, createdByLayer: 1);

            LoadMetadata();
        }

    
        public void RemoveAttributeAsGP(int targetClassId, string attrName)
        {
            var targetClass = Classes.FirstOrDefault(c => c.Id == targetClassId)
                ?? throw new InvalidOperationException("Класс не найден.");

            var attr = targetClass.Attributes.FirstOrDefault(a => a.Name.Equals(attrName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Атрибут «{attrName}» не найден у класса «{targetClass.Name}».");

            
            if (attr.Id == 1)
                throw new InvalidOperationException("КОНФЛИКТ СХЕМЫ: Базовый атрибут «Наименование» (attr_1) является системным и не может быть удалён.");

           
            using (var metaConn = _factory.CreateConnection("db_metadata"))
            {
                using (var checkCmd = new NpgsqlCommand("SELECT COUNT(*) FROM objects WHERE target_table = @tbl AND version = 0", metaConn))
                {
                    checkCmd.Parameters.AddWithValue("tbl", $"object_{targetClass.Id}");
                    if ((long)checkCmd.ExecuteScalar() > 0)
                        throw new InvalidOperationException("КОНФЛИКТ СХЕМЫ: Невозможно удалить атрибут, пока есть неподтверждённые ревизии (v.0) для этого класса. Сначала подтвердите или отклоните их.");
                }

                
                using (var delLinkCmd = new NpgsqlCommand("DELETE FROM class_attrs WHERE id_class = @cid AND id_attr = @aid", metaConn))
                {
                    delLinkCmd.Parameters.AddWithValue("cid", targetClassId);
                    delLinkCmd.Parameters.AddWithValue("aid", attr.Id);
                    delLinkCmd.ExecuteNonQuery();
                }

         
                using (var delAttrCmd = new NpgsqlCommand("DELETE FROM attributes WHERE id = @aid AND NOT EXISTS (SELECT 1 FROM class_attrs WHERE id_attr = @aid)", metaConn))
                {
                    delAttrCmd.Parameters.AddWithValue("aid", attr.Id);
                    delAttrCmd.ExecuteNonQuery();
                }
            }

          
            string[] workerDatabases = { "db_deanery", "db_department", "db_rectorate", "db_ministry" };
            foreach (string dbName in workerDatabases)
            {
                using var targetConn = _factory.CreateConnection(dbName);
                using var alterCmd = new NpgsqlCommand($"ALTER TABLE object_{targetClass.Id} DROP COLUMN IF EXISTS attr_{attr.Id}", targetConn);
                alterCmd.ExecuteNonQuery();
            }

          
            string payload = JsonSerializer.Serialize(new { ClassId = targetClassId, AttributeId = attr.Id, Name = attr.Name, RemovedFrom = workerDatabases });
            int ver = GetNextConfirmedVersion("db_metadata", "class_attrs", attr.Id);
            InsertRevisionLog("db_metadata", "class_attrs", attr.Id, "META_DROP_ATTR", payload, ver, createdByLayer: 1);

            LoadMetadata();
        }

        
        public int AddClassAsGP(string className, string targetDb = "db_deanery")
        {
            if (Classes.Any(c => c.Name.Equals(className, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"КОНФЛИКТ СХЕМЫ: Класс «{className}» уже существует в метаданных.");

            int newClassId;
            using (var metaConn = _factory.CreateConnection("db_metadata"))
            {
                // 1. Добавляем новый класс в classes
                using (var cmd = new NpgsqlCommand("INSERT INTO classes (name, version, db_name) VALUES (@name, '1.0', @db) RETURNING id", metaConn))
                {
                    cmd.Parameters.AddWithValue("name", className);
                    cmd.Parameters.AddWithValue("db", targetDb);
                    newClassId = (int)cmd.ExecuteScalar();
                }

                // 2. Автоматически привязываем к новому классу базовый атрибут id = 1 ("Наименование")
                using (var linkCmd = new NpgsqlCommand("INSERT INTO class_attrs (id_class, id_attr) VALUES (@cid, 1)", metaConn))
                {
                    linkCmd.Parameters.AddWithValue("cid", newClassId);
                    linkCmd.ExecuteNonQuery();
                }
            }

            // 3. Создаём таблицу object_N с одинаковой базовой структурой во всех 4 рабочих базах
            string[] workerDatabases = { "db_deanery", "db_department", "db_rectorate", "db_ministry" };
            string createTableSql = $@"
                CREATE TABLE IF NOT EXISTS object_{newClassId} (
                    id SERIAL PRIMARY KEY,
                    row_version INT NOT NULL DEFAULT 1,
                    attr_1 VARCHAR(255) NOT NULL
                );";

            foreach (string dbName in workerDatabases)
            {
                using var targetConn = _factory.CreateConnection(dbName);
                using var createCmd = new NpgsqlCommand(createTableSql, targetConn);
                createCmd.ExecuteNonQuery();
            }

            // 4. Фиксируем создание класса в журнале ревизий от имени ГП (Слой 1)
            string payload = JsonSerializer.Serialize(new { ClassId = newClassId, Name = className, Table = $"object_{newClassId}", AppliedTo = workerDatabases });
            InsertRevisionLog("db_metadata", "classes", newClassId, "META_ADD_CLASS", payload, version: 1, createdByLayer: 1);

            LoadMetadata();
            return newClassId;
        }


        public void RemoveClassAsGP(int targetClassId)
        {
            var targetClass = Classes.FirstOrDefault(c => c.Id == targetClassId)
                ?? throw new InvalidOperationException("Класс не найден.");

            // Защита 1: запрещаем удалять базовые системные классы (ID с 1 по 5)
            if (targetClass.Id <= 5)
                throw new InvalidOperationException($"КОНФЛИКТ СХЕМЫ: Базовый класс «{targetClass.Name}» (ID: {targetClass.Id}) является системным и не может быть удалён.");

            // Защита 2: проверяем, не ссылаются ли другие классы на этот класс
            foreach (var otherClass in Classes.Where(c => c.Id != targetClass.Id))
            {
                if (otherClass.Attributes.Any(a => a.RefClassId == targetClass.Id))
                    throw new InvalidOperationException($"КОНФЛИКТ ЦЕЛОСТНОСТИ: На класс «{targetClass.Name}» ссылается класс «{otherClass.Name}». Сначала удалите ссылающийся атрибут.");
            }

            using (var metaConn = _factory.CreateConnection("db_metadata"))
            {
                // Защита 3: проверяем, нет ли неподтверждённых ревизий (version = 0) для этого класса
                using (var checkCmd = new NpgsqlCommand("SELECT COUNT(*) FROM objects WHERE target_table = @tbl AND version = 0", metaConn))
                {
                    checkCmd.Parameters.AddWithValue("tbl", $"object_{targetClass.Id}");
                    if ((long)checkCmd.ExecuteScalar() > 0)
                        throw new InvalidOperationException("КОНФЛИКТ СХЕМЫ: Невозможно удалить класс, пока есть неподтверждённые ревизии (v.0) для этой таблицы.");
                }

                // Удаляем класс из classes (связи в class_attrs удалятся автоматически благодаря ON DELETE CASCADE)
                using (var delClassCmd = new NpgsqlCommand("DELETE FROM classes WHERE id = @cid", metaConn))
                {
                    delClassCmd.Parameters.AddWithValue("cid", targetClass.Id);
                    delClassCmd.ExecuteNonQuery();
                }

                // Чистим осиротевшие атрибуты из справочника attributes, если они больше нигде не используются
                using (var cleanAttrsCmd = new NpgsqlCommand("DELETE FROM attributes WHERE id > 5 AND NOT EXISTS (SELECT 1 FROM class_attrs WHERE id_attr = attributes.id)", metaConn))
                {
                    cleanAttrsCmd.ExecuteNonQuery();
                }
            }

            // Физически удаляем таблицу object_N во всех 4 рабочих базах данных
            string[] workerDatabases = { "db_deanery", "db_department", "db_rectorate", "db_ministry" };
            foreach (string dbName in workerDatabases)
            {
                using var targetConn = _factory.CreateConnection(dbName);
                using var dropCmd = new NpgsqlCommand($"DROP TABLE IF EXISTS object_{targetClass.Id} CASCADE", targetConn);
                dropCmd.ExecuteNonQuery();
            }

            // Фиксируем удаление класса в журнале ревизий от имени ГП (Слой 1)
            string payload = JsonSerializer.Serialize(new { ClassId = targetClass.Id, Name = targetClass.Name, DroppedTable = $"object_{targetClass.Id}", DroppedFrom = workerDatabases });
            InsertRevisionLog("db_metadata", "classes", targetClass.Id, "META_DROP_CLASS", payload, version: 1, createdByLayer: 1);

            LoadMetadata();
        }


        private void InsertRevisionLog(string db, string table, int? recId, string action, string json, int version, int createdByLayer)
        {
            using var conn = _factory.CreateConnection("db_metadata");
            string sql = @"
                INSERT INTO objects (target_db, target_table, record_id, action_type, payload, version, created_by_layer)
                VALUES (@db, @tbl, @recId, @act, @payload::jsonb, @ver, @layer)";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("db", db);
            cmd.Parameters.AddWithValue("tbl", table);
            cmd.Parameters.AddWithValue("recId", (object)recId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("act", action);
            cmd.Parameters.AddWithValue("payload", json);
            cmd.Parameters.AddWithValue("ver", version);
            cmd.Parameters.AddWithValue("layer", createdByLayer);
            cmd.ExecuteNonQuery();
        }

        private int GetNextConfirmedVersion(string db, string table, int? recId)
        {
            if (!recId.HasValue) return 1;
            using var conn = _factory.CreateConnection("db_metadata");
            string sql = "SELECT COALESCE(MAX(version), 0) + 1 FROM objects WHERE target_db = @db AND target_table = @tbl AND record_id = @recId AND version > 0";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("db", db);
            cmd.Parameters.AddWithValue("tbl", table);
            cmd.Parameters.AddWithValue("recId", recId.Value);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private int GetCurrentRowVersion(MetaClass metaClass, int id)
        {
            
            using var conn = _factory.CreateConnection(metaClass.DbName);
            using var cmd = new NpgsqlCommand($"SELECT row_version FROM object_{metaClass.Id} WHERE id = @id", conn);
            cmd.Parameters.AddWithValue("id", id);
            object res = cmd.ExecuteScalar();
            return res == null ? 1 : Convert.ToInt32(res);
        }

        private int ApplyDataChange(MetaClass metaClass, string actionType, int? recordId, int expectedRowVersion, Dictionary<string, object> values)
        {
            using var conn = _factory.CreateConnection(metaClass.DbName);
            if (actionType == "INSERT")
            {
                var colNames = metaClass.Attributes.Select(a => a.ColumnName).ToList();
                var paramNames = metaClass.Attributes.Select(a => $"@{a.ColumnName}").ToList();
                string sql = $"INSERT INTO object_{metaClass.Id} ({string.Join(", ", colNames)}) VALUES ({string.Join(", ", paramNames)}) RETURNING id";
                using var cmd = new NpgsqlCommand(sql, conn);
                foreach (var attr in metaClass.Attributes)
                    cmd.Parameters.AddWithValue(attr.ColumnName, values.ContainsKey(attr.ColumnName) && values[attr.ColumnName] != null ? values[attr.ColumnName] : DBNull.Value);
                return (int)cmd.ExecuteScalar();
            }
            else if (actionType == "UPDATE" && recordId.HasValue)
            {
                var setClauses = metaClass.Attributes.Select(a => $"{a.ColumnName} = @{a.ColumnName}").ToList();
                setClauses.Add("row_version = row_version + 1");
                string sql = $"UPDATE object_{metaClass.Id} SET {string.Join(", ", setClauses)} WHERE id = @id AND row_version = @ver";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("id", recordId.Value);
                cmd.Parameters.AddWithValue("ver", expectedRowVersion);
                foreach (var attr in metaClass.Attributes)
                    cmd.Parameters.AddWithValue(attr.ColumnName, values.ContainsKey(attr.ColumnName) && values[attr.ColumnName] != null ? values[attr.ColumnName] : DBNull.Value);
                if (cmd.ExecuteNonQuery() == 0)
                    throw new InvalidOperationException("КОНФЛИКТ ВЕРСИЙ: Запись была изменена другим пользователем или удалена.");
                return recordId.Value;
            }
            else if (actionType == "DELETE" && recordId.HasValue)
            {
                foreach (var otherClass in Classes)
                {
                    foreach (var attr in otherClass.Attributes.Where(a => a.RefClassId == metaClass.Id))
                    {
                        
                        using var checkConn = _factory.CreateConnection(otherClass.DbName);
                        string referenceCheckSql = attr.DataType == "int[]"
                            ? $"SELECT COUNT(*) FROM object_{otherClass.Id} WHERE @targetId = ANY({attr.ColumnName})"
                            : $"SELECT COUNT(*) FROM object_{otherClass.Id} WHERE {attr.ColumnName} = @targetId";
                        using var checkCmd = new NpgsqlCommand(referenceCheckSql, checkConn);
                        checkCmd.Parameters.AddWithValue("targetId", recordId.Value);
                        if ((long)checkCmd.ExecuteScalar() > 0)
                            throw new InvalidOperationException($"КОНФЛИКТ ЦЕЛОСТНОСТИ: Запись используется в «{otherClass.Name}».");
                    }
                }
                using var delCmd = new NpgsqlCommand($"DELETE FROM object_{metaClass.Id} WHERE id = @id", conn);
                delCmd.Parameters.AddWithValue("id", recordId.Value);
                delCmd.ExecuteNonQuery();
                return recordId.Value;
            }
            return recordId ?? 0;
        }

        public Dictionary<string, object> DeserializePayload(MetaClass metaClass, string json)
        {
            var result = new Dictionary<string, object>();
            using var doc = JsonDocument.Parse(json);
            foreach (var attr in metaClass.Attributes)
            {
                if (!doc.RootElement.TryGetProperty(attr.ColumnName, out var prop) || prop.ValueKind == JsonValueKind.Null)
                {
                    result[attr.ColumnName] = null;
                    continue;
                }
                if (attr.DataType == "int")
                    result[attr.ColumnName] = prop.GetInt32();
                else if (attr.DataType == "int[]")
                    result[attr.ColumnName] = prop.EnumerateArray().Select(x => x.GetInt32()).ToArray();
                else
                    result[attr.ColumnName] = prop.GetString();
            }
            return result;
        }


    }
}
