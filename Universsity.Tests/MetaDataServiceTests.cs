using System;
using System.Collections.Generic;
using System.Linq;
using Universsity.Core;
using Xunit;

namespace Universsity.Tests
{
    public class MetaDataServiceTests
    {
        private readonly MetaDataService _service;

        public MetaDataServiceTests()
        {
            _service = new MetaDataService();
            _service.LoadMetadata();
        }

        [Fact]
        public void LoadMetadata_And_CrossDbJoin_ShouldResolveDepartmentNames()
        {

            Assert.True(_service.Classes.Count >= 5);

            var deaneryClass = _service.Classes.First(c => c.Id == 1);
            var objects = _service.GetObjects(deaneryClass);

            Assert.NotEmpty(objects);

            var firstDeanery = objects.First();
            Assert.True(firstDeanery.DisplayValues.ContainsKey("attr_2"));
            Assert.False(string.IsNullOrWhiteSpace(firstDeanery.DisplayValues["attr_2"]?.ToString()));
        }

        [Fact]
        public void Layer3_Insert_ShouldCreateUnapprovedRevisionWithVersionZero()
        {
            var gradesClass = _service.Classes.First(c => c.Id == 5);
            string uniqueStudent = $"Тестовый Студент {Guid.NewGuid():N}";

            var values = new Dictionary<string, object>
            {
                { "attr_1", uniqueStudent },
                { "attr_3", 4 },
                { "attr_4", new[] { 1 } },
                { "attr_5", "На проверке" }
            };
            string resultMsg = _service.SaveChangesByLayer(3, gradesClass, "INSERT", null, 1, values);

            Assert.Contains("статусом 0", resultMsg);
            var revisions = _service.GetRevisions();
            var createdRev = revisions.FirstOrDefault(r => r.PayloadJson.Contains(uniqueStudent));

            Assert.NotNull(createdRev);
            Assert.Equal(0, createdRev.Version);
            Assert.Equal(3, createdRev.CreatedByLayer);
        }

        [Fact]
        public void Layer2_ApproveRevision_ShouldApplyDataAndIncrementVersionToOne()
        {
            var gradesClass = _service.Classes.First(c => c.Id == 5);
            string uniqueStudent = $"Студент на утверждение {Guid.NewGuid():N}";

            var draftValues = new Dictionary<string, object>
            {
                { "attr_1", uniqueStudent },
                { "attr_3", 3 },
                { "attr_4", new[] { 1 } },
                { "attr_5", "На проверке" }
            };
            _service.SaveChangesByLayer(3, gradesClass, "INSERT", null, 1, draftValues);

            var rev = _service.GetRevisions().First(r => r.PayloadJson.Contains(uniqueStudent));
            Assert.Equal(0, rev.Version);
            var approvedValues = new Dictionary<string, object>
            {
                { "attr_1", uniqueStudent },
                { "attr_3", 5 },
                { "attr_4", new[] { 1 } },
                { "attr_5", "Официально выставлено" }
            };
            _service.ApproveRevision(2, rev, approvedValues);
            var updatedRev = _service.GetRevisions().First(r => r.Id == rev.Id);
            Assert.Equal(1, updatedRev.Version);

            var dbRecord = _service.GetObjects(gradesClass).FirstOrDefault(o => o.DisplayValues["attr_1"]?.ToString() == uniqueStudent);
            Assert.NotNull(dbRecord);
            Assert.Equal("5", dbRecord.DisplayValues["attr_3"]?.ToString());
            _service.SaveChangesByLayer(1, gradesClass, "DELETE", dbRecord.Id, dbRecord.RowVersion, dbRecord.RawValues);
        }

        [Fact]
        public void UpdateObject_WithOutdatedRowVersion_ShouldThrowConcurrencyConflict()
        {
            var deptClass = _service.Classes.First(c => c.Id == 2);
            var targetDept = _service.GetObjects(deptClass).First();

            int outdatedVersion = targetDept.RowVersion - 1;

            var ex = Assert.Throws<InvalidOperationException>(() =>
                _service.SaveChangesByLayer(1, deptClass, "UPDATE", targetDept.Id, outdatedVersion, targetDept.RawValues));

            Assert.Contains("КОНФЛИКТ ВЕРСИЙ", ex.Message);
        }

        [Fact]
        public void DeleteDepartment_UsedInDeanery_ShouldThrowIntegrityConflict()
        {
            var deptClass = _service.Classes.First(c => c.Id == 2);
            var usedDept = _service.GetObjects(deptClass).First(d => d.Id == 1);

            var ex = Assert.Throws<InvalidOperationException>(() =>
                _service.SaveChangesByLayer(1, deptClass, "DELETE", usedDept.Id, usedDept.RowVersion, usedDept.RawValues));

            Assert.Contains("КОНФЛИКТ ЦЕЛОСТНОСТИ", ex.Message);
        }

        [Fact]
        public void SystemCoreProtection_ShouldForbidDeletingSystemClassOrBaseAttribute()
        {

            var classEx = Assert.Throws<InvalidOperationException>(() => _service.RemoveClassAsGP(1));
            Assert.Contains("КОНФЛИКТ СХЕМЫ", classEx.Message);

            var attrEx = Assert.Throws<InvalidOperationException>(() => _service.RemoveAttributeAsGP(1, "Наименование"));
            Assert.Contains("КОНФЛИКТ СХЕМЫ", attrEx.Message);
        }

        [Fact]
        public void Layer1_GP_DirectInsert_ShouldBypassZeroVersion()
        {
            var rectorateClass = _service.Classes.First(c => c.Id == 3);
            string uniqueName = $"Подразделение ГП {Guid.NewGuid():N}";

            var values = new Dictionary<string, object> { { "attr_1", uniqueName } };
            string msg = _service.SaveChangesByLayer(1, rectorateClass, "INSERT", null, 1, values);

            Assert.Contains("версия ревизии: 1", msg);

            var dbRecord = _service.GetObjects(rectorateClass).FirstOrDefault(o => o.DisplayValues["attr_1"]?.ToString() == uniqueName);
            Assert.NotNull(dbRecord);

            _service.SaveChangesByLayer(1, rectorateClass, "DELETE", dbRecord.Id, dbRecord.RowVersion, dbRecord.RawValues);

        }

        [Fact]
        public void RevisionVersioning_MultipleUpdates_ShouldIncrementVersionSequentially()
        {
            var rectorateClass = _service.Classes.First(c => c.Id == 3);
            string initialName = $"Отдел v1 {Guid.NewGuid():N}";


            _service.SaveChangesByLayer(1, rectorateClass, "INSERT", null, 1, new Dictionary<string, object> { { "attr_1", initialName } });
            var record = _service.GetObjects(rectorateClass).First(o => o.DisplayValues["attr_1"]?.ToString() == initialName);


            string updatedName = $"Отдел v2 {Guid.NewGuid():N}";
            _service.SaveChangesByLayer(1, rectorateClass, "UPDATE", record.Id, record.RowVersion, new Dictionary<string, object> { { "attr_1", updatedName } });

            var latestRev = _service.GetRevisions()
                .Where(r => r.TargetTable == "object_3" && r.RecordId == record.Id)
                .OrderByDescending(r => r.Version)
                .First();

            Assert.Equal(2, latestRev.Version);

            var updatedRecord = _service.GetObjects(rectorateClass).First(o => o.Id == record.Id);
            _service.SaveChangesByLayer(1, rectorateClass, "DELETE", updatedRecord.Id, updatedRecord.RowVersion, updatedRecord.RawValues);
        }

        [Fact]
        public void Layer3_ApproveRevision_ShouldThrowUnauthorizedException()
        {
            var dummyRev = new RevisionRecord { Id = 999, Version = 0, CreatedByLayer = 3 };

            var ex = Assert.Throws<InvalidOperationException>(() => _service.ApproveRevision(3, dummyRev));
            Assert.Contains("не имеет прав на подтверждение", ex.Message);
        }

        [Fact]
        public void Layer1_GP_AddAndRemoveClass_ShouldSyncAcrossAllDatabases()
        {
            string testClassName = $"ТестКласс_{Guid.NewGuid():N}".Substring(0, 20);

            int newClassId = _service.AddClassAsGP(testClassName);
            Assert.True(newClassId > 5);
            Assert.Contains(_service.Classes, c => c.Id == newClassId && c.Name == testClassName);

            _service.RemoveClassAsGP(newClassId);
            Assert.DoesNotContain(_service.Classes, c => c.Id == newClassId);
        }
        [Fact]
        public void Layer1_GP_AddAndRemoveAttribute_ShouldSyncAcrossAllDatabases()
        {
            string testAttrName = $"ТестПоле_{Guid.NewGuid():N}".Substring(0, 18);

            _service.AddAttributeAsGP(4, testAttrName, "string"); 
            var ministryClass = _service.Classes.First(c => c.Id == 4);
            Assert.Contains(ministryClass.Attributes, a => a.Name == testAttrName);


            _service.RemoveAttributeAsGP(4, testAttrName);
            ministryClass = _service.Classes.First(c => c.Id == 4);
            Assert.DoesNotContain(ministryClass.Attributes, a => a.Name == testAttrName);
        }
        [Fact]
        public void SchemaConflict_DropAttributeWithUnapprovedRevision_ShouldThrow()
        {
            string testAttrName = $"КонфликтПоле_{Guid.NewGuid():N}".Substring(0, 18);
            var ministryClass = _service.Classes.First(c => c.Id == 4);

            _service.AddAttributeAsGP(4, testAttrName, "string");
            _service.SaveChangesByLayer(3, ministryClass, "INSERT", null, 1, new Dictionary<string, object> { { "attr_1", "Черновик МинОбр" } });

            var ex = Assert.Throws<InvalidOperationException>(() => _service.RemoveAttributeAsGP(4, testAttrName));
            Assert.Contains("КОНФЛИКТ СХЕМЫ", ex.Message);

            var pendingRev = _service.GetRevisions().First(r => r.TargetTable == "object_4" && r.Version == 0);
            _service.ApproveRevision(1, pendingRev);

            var tempRecord = _service.GetObjects(ministryClass).First(o => o.DisplayValues["attr_1"]?.ToString() == "Черновик МинОбр");
            _service.SaveChangesByLayer(1, ministryClass, "DELETE", tempRecord.Id, tempRecord.RowVersion, tempRecord.RawValues);
            _service.RemoveAttributeAsGP(4, testAttrName);
        }


        [Fact]
        public void ApproveRevision_AlreadyApproved_ShouldThrow()
        {
            var approvedRev = new RevisionRecord { Id = 1, Version = 1, CreatedByLayer = 3 };

            var ex = Assert.Throws<InvalidOperationException>(() => _service.ApproveRevision(1, approvedRev));
            Assert.Contains("уже подтверждена", ex.Message);
        }

        [Fact]
        public void GpOperations_WithNonExistentEntities_ShouldThrow()
        {
            
            var addAttrEx = Assert.Throws<InvalidOperationException>(() => _service.AddAttributeAsGP(99999, "Поле", "string"));
            Assert.Contains("Класс не найден", addAttrEx.Message);

            
            var remAttrEx = Assert.Throws<InvalidOperationException>(() => _service.RemoveAttributeAsGP(1, "НесуществующееПоле_XYZ"));
            Assert.Contains("не найден", remAttrEx.Message);


            var remClassEx = Assert.Throws<InvalidOperationException>(() => _service.RemoveClassAsGP(99999));
            Assert.Contains("Класс не найден", remClassEx.Message);
        }

        [Fact]
        public void AddClassAsGP_DuplicateClassName_ShouldThrowSchemaConflict()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => _service.AddClassAsGP("Деканат"));
            Assert.Contains("КОНФЛИКТ СХЕМЫ", ex.Message);
        }


    }
}
    


