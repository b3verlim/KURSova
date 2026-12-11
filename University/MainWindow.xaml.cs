using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Universsity.Core;

namespace University
{
    public partial class MainWindow : Window
    {
        private readonly MetaDataService _metaService = new();
        private List<DynamicObject> _currentObjects = new();
        private int _currentLayer = 1; // 1 = ГП, 2 = Промежуточный, 3 = Нижний

        public MainWindow()
        {
            InitializeComponent();
            LoadSystem();
            LayerComboBox.SelectedIndex = 0; // По умолчанию Слой 1 (ГП)
        }

        private void LoadSystem()
        {
            try
            {
                _metaService.LoadMetadata();
                ClassesListBox.ItemsSource = _metaService.Classes;
                if (_metaService.Classes.Count > 0)
                    ClassesListBox.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка подключения к db_metadata:\n{ex.Message}", "Ошибка БД", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Переключение слоёв (1: ГП, 2 = Промежуточный, 3 = Нижний)
        private void LayerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LayerComboBox.SelectedItem is not ComboBoxItem item) return;
            _currentLayer = int.Parse(item.Tag.ToString());

            // Настраиваем права интерфейса в зависимости от слоя по ТЗ
            AddAttrGpButton.IsEnabled = (_currentLayer == 1);          // Менять метаданные может только 1 слой (ГП)
            AddClassGpButton.IsEnabled = (_currentLayer == 1);
            RemoveClassGpButton.IsEnabled = (_currentLayer == 1);
            RemoveAttrGpButton.IsEnabled = (_currentLayer == 1);
            ApproveRevButton.IsEnabled = (_currentLayer != 3);         // Подтверждать ревизии могут только 1 и 2 слои
            EditAndApproveRevButton.IsEnabled = (_currentLayer != 3);

            ApplyLayerFilter();
            RefreshGrid();
            RefreshRevisions();
        }

        private void ClassesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshGrid();

        private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source is TabControl && MainTabControl.SelectedIndex == 1)
                RefreshRevisions();
        }

        private void RefreshGrid()
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;

            try
            {
                HeaderText.Text = $"{selectedClass.Name} (Активный слой: {_currentLayer})";
                DbInfoText.Text = $"База данных: {selectedClass.DbName} | Таблица: object_{selectedClass.Id}";

                _currentObjects = _metaService.GetObjects(selectedClass);

                DataTable table = new();
                table.Columns.Add("ID", typeof(int));
                table.Columns.Add("Версия", typeof(int));

                foreach (var attr in selectedClass.Attributes)
                    table.Columns.Add(attr.Name, typeof(string));

                foreach (var obj in _currentObjects)
                {
                    DataRow row = table.NewRow();
                    row["ID"] = obj.Id;
                    row["Версия"] = obj.RowVersion;

                    foreach (var attr in selectedClass.Attributes)
                        row[attr.Name] = obj.DisplayValues.TryGetValue(attr.ColumnName, out var val) ? val?.ToString() : "";

                    table.Rows.Add(row);
                }

                ObjectsGrid.Columns.Clear();
                foreach (DataColumn col in table.Columns)
                {
                    ObjectsGrid.Columns.Add(new DataGridTextColumn
                    {
                        Header = col.ColumnName,
                        Binding = new System.Windows.Data.Binding($"[{col.ColumnName}]"),
                        Width = (col.ColumnName == "ID" || col.ColumnName == "Версия") ? 65 : new DataGridLength(1, DataGridLengthUnitType.Star)
                    });
                }

                ObjectsGrid.ItemsSource = table.DefaultView;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка загрузки данных:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RefreshRevisions()
        {
            try
            {
                var allRevisions = _metaService.GetRevisions();

                if (_currentLayer == 1)
                {
                    // 1 слой (ГП) видит весь журнал ревизий всех уровней и изменений метаданных
                    RevisionsGrid.ItemsSource = allRevisions;
                }
                else if (_currentLayer == 2)
                {
                    // 2 слой (Промежуточный блок) видит ревизии только по своим объектам (object_1, object_5)
                    RevisionsGrid.ItemsSource = allRevisions
                        .Where(r => r.TargetTable == "object_1" || r.TargetTable == "object_5")
                        .ToList();
                }
                else
                {
                    // 3 слой (Нижний блок) видит ревизии только по своим объектам (object_2, object_5)
                    RevisionsGrid.ItemsSource = allRevisions
                        .Where(r => r.TargetTable == "object_2" || r.TargetTable == "object_5")
                        .ToList();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка загрузки журнала ревизий:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private DynamicObject GetSelectedDynamicObject()
        {
            if (ObjectsGrid.SelectedItem is not DataRowView rowView) return null;
            int id = (int)rowView["ID"];
            return _currentObjects.FirstOrDefault(o => o.Id == id);
        }
        private void ApplyLayerFilter()
        {
            List<MetaClass> visibleClasses;

            if (_currentLayer == 1)
            {
                // 1 слой (ГП): видит абсолютно все классы системы
                visibleClasses = _metaService.Classes.ToList();
            }
            else if (_currentLayer == 2)
            {
                // 2 слой (Промежуточный — Блок N1 Деканат): отвечает только за Деканат (1) и Оценки (5)
                visibleClasses = _metaService.Classes.Where(c => c.Id == 1 || c.Id == 5).ToList();
            }
            else
            {
                // 3 слой (Нижний уровень — Блок N1 Кафедра): отвечает только за Кафедру (2) и Оценки (5)
                visibleClasses = _metaService.Classes.Where(c => c.Id == 2 || c.Id == 5).ToList();
            }

            var prevSelectedId = (ClassesListBox.SelectedItem as MetaClass)?.Id;
            ClassesListBox.ItemsSource = visibleClasses;

            // Сохраняем выбор, если класс доступен в новом слое, иначе выбираем первый доступный
            var toSelect = visibleClasses.FirstOrDefault(c => c.Id == prevSelectedId) ?? visibleClasses.FirstOrDefault();
            ClassesListBox.SelectedItem = toSelect;
        }

        // --- ДОБАВЛЕНИЕ / РЕДАКТИРОВАНИЕ / УДАЛЕНИЕ С УЧЁТОМ СЛОЯ ---

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;

            var editor = new ObjectEditorWindow(selectedClass, _metaService) { Owner = this };
            if (editor.ShowDialog() == true)
            {
                try
                {
                    string msg = _metaService.SaveChangesByLayer(_currentLayer, selectedClass, "INSERT", null, 1, editor.ResultValues);
                    MessageBox.Show(msg, "Результат операции", MessageBoxButton.OK, MessageBoxImage.Information);
                    RefreshGrid();
                    RefreshRevisions();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private void EditButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;
            var targetObj = GetSelectedDynamicObject();
            if (targetObj == null)
            {
                MessageBox.Show("Выберите строку в таблице для редактирования.", "Внимание");
                return;
            }

            var editor = new ObjectEditorWindow(selectedClass, _metaService, targetObj) { Owner = this };
            if (editor.ShowDialog() == true)
            {
                try
                {
                    string msg = _metaService.SaveChangesByLayer(_currentLayer, selectedClass, "UPDATE", targetObj.Id, targetObj.RowVersion, editor.ResultValues);
                    MessageBox.Show(msg, "Результат операции", MessageBoxButton.OK, MessageBoxImage.Information);
                    RefreshGrid();
                    RefreshRevisions();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Конфликт / Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                    RefreshGrid();
                }
            }
        }

        private void RemoveAttrGpButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;

            string availableAttrs = string.Join(", ", selectedClass.Attributes.Select(a => a.Name));
            string attrName = Microsoft.VisualBasic.Interaction.InputBox(
                $"Доступные атрибуты: {availableAttrs}\n\nВведите точное название атрибута для удаления:",
                "ГП: Удаление атрибута из схемы", "");

            if (string.IsNullOrWhiteSpace(attrName)) return;

            try
            {
                _metaService.RemoveAttributeAsGP(selectedClass.Id, attrName.Trim());
                ApplyLayerFilter();
                RefreshGrid();
                MessageBox.Show($"Атрибут «{attrName}» удалён из метаданных и из всех 4 рабочих баз!", "ГП: Успех");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Ошибка / Конфликт схемы", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void AddClassGpButton_Click(object sender, RoutedEventArgs e)
        {
            string className = Microsoft.VisualBasic.Interaction.InputBox(
                "Введите название нового класса (сущности), например «Библиотека» или «Общежитие»:",
                "ГП: Создание нового класса в метамодели", "Библиотека");

            if (string.IsNullOrWhiteSpace(className)) return;

            try
            {
                int newId = _metaService.AddClassAsGP(className.Trim());
                ApplyLayerFilter();
                ClassesListBox.SelectedItem = _metaService.Classes.FirstOrDefault(c => c.Id == newId);
                RefreshRevisions();

                MessageBox.Show(
                    $"Новый класс «{className}» (ID: {newId}) создан!\nТаблица object_{newId} развёрнута во всех 4 рабочих базах данных.",
                    "ГП: Класс создан", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Ошибка / Конфликт схемы", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void RemoveClassGpButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;

            var confirm = MessageBox.Show(
                $"Вы действительно хотите удалить класс «{selectedClass.Name}» (ID: {selectedClass.Id})?\n\nТаблица object_{selectedClass.Id} и все её данные будут удалены из всех 4 рабочих баз данных!",
                "ГП: Подтверждение удаления класса", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                string deletedName = selectedClass.Name;
                _metaService.RemoveClassAsGP(selectedClass.Id);
                ApplyLayerFilter();
                RefreshGrid();
                RefreshRevisions();

                MessageBox.Show($"Класс «{deletedName}» успешно удалён из метаданных и из всех 4 рабочих баз!", "ГП: Класс удалён", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Ошибка / Конфликт схемы", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }


        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;
            var targetObj = GetSelectedDynamicObject();
            if (targetObj == null)
            {
                MessageBox.Show("Выберите строку в таблице для удаления.", "Внимание");
                return;
            }

            if (MessageBox.Show("Выполнить удаление записи?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try
                {
                    string msg = _metaService.SaveChangesByLayer(_currentLayer, selectedClass, "DELETE", targetObj.Id, targetObj.RowVersion, targetObj.RawValues);
                    MessageBox.Show(msg, "Результат операции", MessageBoxButton.OK, MessageBoxImage.Information);
                    RefreshGrid();
                    RefreshRevisions();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Конфликт / Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        // --- ПОДТВЕРЖДЕНИЕ РЕВИЗИЙ (Слой 2 и Слой 1) ---

        private void ApproveRevButton_Click(object sender, RoutedEventArgs e)
        {
            if (RevisionsGrid.SelectedItem is not RevisionRecord rev)
            {
                MessageBox.Show("Выберите ревизию со статусом 0 в журнале.", "Внимание");
                return;
            }

            try
            {
                _metaService.ApproveRevision(_currentLayer, rev);
                MessageBox.Show("Ревизия подтверждена! Данные применены в таблицу, версия увеличена.", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshRevisions();
                RefreshGrid();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Ошибка подтверждения", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // Сценарий: Деканат корректирует оценку из ревизии кафедры перед официальным утверждением
        private void EditAndApproveRevButton_Click(object sender, RoutedEventArgs e)
        {
            if (RevisionsGrid.SelectedItem is not RevisionRecord rev)
            {
                MessageBox.Show("Выберите ревизию со статусом 0 в журнале.", "Внимание");
                return;
            }

            if (rev.Version > 0)
            {
                MessageBox.Show("Эта ревизия уже подтверждена.", "Внимание");
                return;
            }

            var metaClass = _metaService.Classes.FirstOrDefault(c => $"object_{c.Id}" == rev.TargetTable && c.DbName == rev.TargetDb);
            if (metaClass == null) return;

           
            var tempObj = new DynamicObject
            {
                Id = rev.RecordId ?? 0,
                RawValues = _metaService.DeserializePayload(metaClass, rev.PayloadJson)
            };

            var editor = new ObjectEditorWindow(metaClass, _metaService, tempObj) { Owner = this };
            editor.Title = $"Проверка и корректировка ревизии #{rev.Id}";

            if (editor.ShowDialog() == true)
            {
                try
                {
                    _metaService.ApproveRevision(_currentLayer, rev, editor.ResultValues);
                    MessageBox.Show("Данные скорректированы и официально утверждены!", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                    RefreshRevisions();
                    RefreshGrid();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Ошибка утверждения", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        // --- ДОБАВЛЕНИЕ АТРИБУТА ДЛЯ 1-ГО СЛОЯ (ГП) ---
        private void AddAttrGpButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClassesListBox.SelectedItem is not MetaClass selectedClass) return;

            string attrName = Microsoft.VisualBasic.Interaction.InputBox(
                $"Введите название нового атрибута для класса «{selectedClass.Name}»:",
                "ГП: Изменение метамодели", "Примечание");

            if (string.IsNullOrWhiteSpace(attrName)) return;

            try
            {
                _metaService.AddAttributeAsGP(selectedClass.Id, attrName.Trim(), "string");

               
                ApplyLayerFilter();
                RefreshGrid();



                MessageBox.Show($"Атрибут «{attrName}» добавлен в метаданные и в таблицу {selectedClass.DbName}.object_{selectedClass.Id}!", "ГП: Успех");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка изменения схемы:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshGrid();

        private void RefreshRevisionsButton_Click(object sender, RoutedEventArgs e) => RefreshRevisions();

        private void NewWindowButton_Click(object sender, RoutedEventArgs e)
        {
            var secondWindow = new MainWindow { Title = "Распределенная БД ВУЗа — Окно №2 (Параллельная сессия)" };
            secondWindow.Show();
        }
    }
}