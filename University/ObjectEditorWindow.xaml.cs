
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Universsity.Core;

namespace University
{
    /// <summary>
    /// Логика редактора динамических объектов.
    /// </summary>
    public partial class ObjectEditorWindow : Window
    {
        private readonly MetaClass _metaClass;
        private readonly MetaDataService _metaService;
        private readonly DynamicObject _existingObject;

        private readonly Dictionary<string, Control> _inputControls = new();

        public Dictionary<string, object> ResultValues { get; private set; } = new();

        public ObjectEditorWindow(
            MetaClass metaClass,
            MetaDataService metaService,
            DynamicObject existingObject = null)
        {
            InitializeComponent();

            _metaClass = metaClass;
            _metaService = metaService;
            _existingObject = existingObject;

            Title = existingObject == null
                ? $"Добавить: {metaClass.Name}"
                : $"Редактировать: {metaClass.Name} (v.{existingObject.RowVersion})";

            BuildDynamicForm();
        }

        private void BuildDynamicForm()
        {
            foreach (var attr in _metaClass.Attributes)
            {
                FieldsPanel.Children.Add(new TextBlock
                {
                    Text = attr.Name,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 8, 0, 4)
                });

                object currentVal = null;
                _existingObject?.RawValues.TryGetValue(
                    attr.ColumnName,
                    out currentVal);

                if (attr.RefClassId.HasValue)
                {
                    var refClass = _metaService.Classes
                        .FirstOrDefault(c => c.Id == attr.RefClassId.Value);

                    bool isMultiple = attr.DataType == "int[]";

                    var listBox = new ListBox
                    {
                        Height = 120,
                        SelectionMode = isMultiple
                            ? SelectionMode.Extended
                            : SelectionMode.Single,
                        DisplayMemberPath = "DisplayName"
                    };

                    if (refClass != null)
                    {
                        var refObjects = _metaService.GetObjects(refClass);

                        int[] selectedIds = currentVal is int[] ids
                            ? ids
                            : currentVal is int singleId
                                ? new[] { singleId }
                                : Array.Empty<int>();

                        foreach (var refObj in refObjects)
                        {
                            var item = new RefItem
                            {
                                Id = refObj.Id,
                                DisplayName = refObj.DisplayValues
                                    .TryGetValue("attr_1", out var displayValue)
                                        ? displayValue?.ToString() ?? $"ID {refObj.Id}"
                                        : $"ID {refObj.Id}"
                            };

                            listBox.Items.Add(item);

                            if (selectedIds.Contains(refObj.Id))
                            {
                                if (isMultiple)
                                {
                                    listBox.SelectedItems.Add(item);
                                }
                                else
                                {
                                    listBox.SelectedItem = item;
                                }
                            }
                        }
                    }

                    FieldsPanel.Children.Add(listBox);
                    _inputControls[attr.ColumnName] = listBox;
                }
                else
                {
                    var textBox = new TextBox
                    {
                        Text = currentVal?.ToString() ?? "",
                        Padding = new Thickness(4)
                    };

                    FieldsPanel.Children.Add(textBox);
                    _inputControls[attr.ColumnName] = textBox;
                }
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ResultValues.Clear();

                foreach (var attr in _metaClass.Attributes)
                {
                    var control = _inputControls[attr.ColumnName];

                    if (control is ListBox listBox)
                    {
                        if (attr.DataType == "int[]")
                        {
                            int[] ids = listBox.SelectedItems
                                .Cast<RefItem>()
                                .Select(x => x.Id)
                                .ToArray();

                            ResultValues[attr.ColumnName] = ids;
                        }
                        else
                        {
                            var selected = listBox.SelectedItem as RefItem;

                            ResultValues[attr.ColumnName] = selected?.Id;
                        }
                    }
                    else if (control is TextBox textBox)
                    {
                        if (attr.DataType == "int")
                        {
                            if (!int.TryParse(textBox.Text, out int num))
                            {
                                MessageBox.Show(
                                    $"Поле «{attr.Name}» должно содержать целое число.",
                                    "Проверка данных",
                                    MessageBoxButton.OK,
                                    MessageBoxImage.Warning);

                                textBox.Focus();
                                return;
                            }

                            ResultValues[attr.ColumnName] = num;
                        }
                        else
                        {
                            ResultValues[attr.ColumnName] = textBox.Text.Trim();
                        }
                    }
                }

                DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Ошибка ввода данных: {ex.Message}",
                    "Ошибка",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private class RefItem
        {
            public int Id { get; set; }
            public string DisplayName { get; set; }
        }
    }
}
