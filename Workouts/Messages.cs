// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;

namespace AppShelf.Workouts
{
    internal sealed class Messages
    {
        internal CultureInfo Culture { get { return CultureInfo.GetCultureInfo(UiLanguage.Current); } }

        internal string Title { get { return UiLanguage.T("Дневник тренировок", "Workout Journal"); } }
        internal string ProblemText(Problem error)
        {
            string row = error.Row < 0 ? "" : UiLanguage.T("Строка ", "Row ") + (error.Row + 1) + ": ";
            switch (error.Fault)
            {
                case Fault.Empty: return UiLanguage.T("Добавьте упражнение и хотя бы один подход.", "Add an exercise and at least one set.");
                case Fault.Name: return row + UiLanguage.T("введите название до 100 знаков.", "enter an exercise name, up to 100 characters.");
                case Fault.ExerciseChoice: return row + UiLanguage.T("откройте список справа от названия и выберите точное упражнение или создайте своё.",
                    "open the list beside the name and choose the exact exercise or create a custom one.");
                case Fault.Rows: return UiLanguage.T("В одной тренировке может быть до 40 упражнений.", "Up to 40 exercises per workout.");
                case Fault.Sets: return row + UiLanguage.T("укажите от 1 до 30 подходов.", "enter 1 to 30 sets.");
                case Fault.Gap: return row + UiLanguage.T("заполните пропущенный подход или сдвиньте следующие влево.",
                    "fill in the missing set or move later sets to the left.");
                case Fault.Reps: return row + UiLanguage.T("число повторений должно быть целым, от 1 до 9999.",
                    "enter a whole number of repetitions from 1 to 9999.");
                case Fault.Weight: return row + UiLanguage.T("вес в кг от 0,001 до 9999,999, не более 3 знаков после запятой. Можно не указывать.",
                    "weight in kg: 0.001 to 9999.999, up to 3 decimal places, or leave empty.");
                case Fault.Mixed: return row + UiLanguage.T("вес по подходам различается. Для нового подхода задайте общий вес или добавьте строку.",
                    "sets have different weights. Enter a common weight or add another row.");
                case Fault.Rest: return UiLanguage.T("Укажите отдых в мин:сек от 0:00 до 99:59, например 1:30, или оставьте поле пустым.",
                    "Enter rest as min:sec from 0:00 to 99:59, e.g. 1:30, or leave it blank.");
                case Fault.Day: return UiLanguage.T("Укажите дату тренировки.", "Enter a valid workout date.");
                case Fault.Version: return UiLanguage.T("Эта версия дневника не поддерживается. Файл не изменён. Обновите AppShelf.",
                    "Unsupported journal version. The file is unchanged. Update AppShelf.");
                case Fault.Damaged: return UiLanguage.T("Не удалось прочитать journal.json. Файл не изменён. Проверьте файл.",
                    "Cannot read journal.json. The file is unchanged. Check the file.");
                case Fault.Large: return UiLanguage.T("Дневник превышает лимит файла (4 МиБ). Запись отменена.",
                    "The journal exceeds the 4 MiB file limit. Not saved.");
                case Fault.Changed: return UiLanguage.T("Записи изменились вне окна. Файл не перезаписан. Скопируйте правки и заново откройте дневник.",
                    "The file changed elsewhere. Nothing was overwritten. Copy your edits and reopen the journal.");
                default: return UiLanguage.T("Не удалось открыть или сохранить дневник. Проверьте доступ к папке и свободное место.",
                    "Cannot open or save the journal. Check folder access and free space.");
            }
        }
    }
}
