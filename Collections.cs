// Local user collections. No cloud, preloaded user entries, or dependency on AppShelf launcher data.
// Written for the Windows .NET Framework C# compiler as well as the .NET 8 project.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace AppShelf
{
    [DataContract]
    public sealed class CollectionField
    {
        [DataMember(Name = "key")] public string Key;
        [DataMember(Name = "name")] public string Name;
        // text, multiline, url
        [DataMember(Name = "type")] public string Type = "text";

        public CollectionField Copy()
        {
            return new CollectionField { Key = Key, Name = Name, Type = Type };
        }
    }

    [DataContract]
    public sealed class CollectionValue
    {
        [DataMember(Name = "key")] public string Key;
        [DataMember(Name = "value")] public string Value;

        public CollectionValue Copy()
        {
            return new CollectionValue { Key = Key, Value = Value };
        }
    }

    [DataContract]
    public sealed class CollectionAction
    {
        // ISO 8601 UTC timestamp, the user must explicitly confirm to create a history event.
        [DataMember(Name = "atUtc")] public string AtUtc;
        [DataMember(Name = "label")] public string Label;

        public CollectionAction Copy()
        {
            return new CollectionAction { AtUtc = AtUtc, Label = Label };
        }
    }

    [DataContract]
    public sealed class CollectionEntry
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "title")] public string Title;
        [DataMember(Name = "description", EmitDefaultValue = false)] public string Description;
        // Optional source product page; unlike coverFile this is a shareable URL.
        [DataMember(Name = "sourceUrl", EmitDefaultValue = false)] public string SourceUrl;
        [DataMember(Name = "tags")] public List<string> Tags = new List<string>();
        [DataMember(Name = "values")] public List<CollectionValue> Values = new List<CollectionValue>();
        [DataMember(Name = "completed", EmitDefaultValue = false)] public bool Completed;
        // Filename in Collections/Images, not a machine-specific path or remote URL.
        [DataMember(Name = "coverFile", EmitDefaultValue = false)] public string CoverFile;
        [DataMember(Name = "history")] public List<CollectionAction> History = new List<CollectionAction>();

        public CollectionEntry Copy()
        {
            CollectionEntry next = new CollectionEntry
            {
                Id = Id, Title = Title, Description = Description, SourceUrl = SourceUrl,
                Completed = Completed, CoverFile = CoverFile
            };
            if (Tags != null) next.Tags.AddRange(Tags);
            if (Values != null) foreach (CollectionValue value in Values) next.Values.Add(value.Copy());
            if (History != null) foreach (CollectionAction action in History) next.History.Add(action.Copy());
            return next;
        }
    }

    [DataContract]
    public sealed class CollectionDefinition
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "name")] public string Name;
        // "custom" or a preset ID. Preset fields are copied, never loaded as user entries.
        [DataMember(Name = "template")] public string Template = "custom";
        [DataMember(Name = "confirmationLabel")] public string ConfirmationLabel = "Выбрано";
        [DataMember(Name = "fields")] public List<CollectionField> Fields = new List<CollectionField>();
        [DataMember(Name = "entries")] public List<CollectionEntry> Entries = new List<CollectionEntry>();

        public CollectionDefinition Copy()
        {
            CollectionDefinition next = new CollectionDefinition
            {
                Id = Id, Name = Name, Template = Template, ConfirmationLabel = ConfirmationLabel
            };
            if (Fields != null) foreach (CollectionField field in Fields) next.Fields.Add(field.Copy());
            if (Entries != null) foreach (CollectionEntry entry in Entries) next.Entries.Add(entry.Copy());
            return next;
        }
    }

    [DataContract]
    public sealed class CollectionDocument
    {
        [DataMember(Name = "version")] public int Version = 1;
        [DataMember(Name = "collections")] public List<CollectionDefinition> Collections = new List<CollectionDefinition>();

        public CollectionDocument Copy()
        {
            CollectionDocument next = new CollectionDocument { Version = Version };
            if (Collections != null)
                foreach (CollectionDefinition collection in Collections) next.Collections.Add(collection.Copy());
            return next;
        }
    }

    // Accept both a full exported document and a single AI-authored collection:
    // {"name":"...","fields":[...],"entries":[...]}.
    // These fields are assigned by DataContractJsonSerializer, not application code.
#pragma warning disable 0649
    [DataContract]
    internal sealed class CollectionImportShape
    {
        [DataMember(Name = "version", EmitDefaultValue = false)] public int Version;
        [DataMember(Name = "collections", EmitDefaultValue = false)]
        public List<CollectionDefinition> Collections;
        [DataMember(Name = "name", EmitDefaultValue = false)] public string Name;
        [DataMember(Name = "template", EmitDefaultValue = false)] public string Template;
        [DataMember(Name = "confirmationLabel", EmitDefaultValue = false)] public string ConfirmationLabel;
        [DataMember(Name = "fields", EmitDefaultValue = false)] public List<CollectionField> Fields;
        [DataMember(Name = "entries", EmitDefaultValue = false)] public List<CollectionEntry> Entries;
    }
#pragma warning restore 0649

    internal sealed class CollectionTemplate
    {
        public readonly string Key;
        public readonly string Title;
        public readonly string Confirmation;
        public readonly List<CollectionField> Fields;

        public CollectionTemplate(string key, string title, string confirmation, params CollectionField[] fields)
        {
            Key = key; Title = title; Confirmation = confirmation;
            Fields = new List<CollectionField>(fields);
        }
    }

    internal static class CollectionTemplates
    {
        private static CollectionField Field(string key, string title, string type)
        {
            return new CollectionField { Key = key, Name = title, Type = type };
        }

        internal static CollectionTemplate[] All
        {
            get { return new CollectionTemplate[]
            {
            new CollectionTemplate("custom", UiLanguage.T("Пустая подборка", "Blank collection"), UiLanguage.T("Выбрано", "Selected")),
            new CollectionTemplate("recipes", UiLanguage.T("Рецепты", "Recipes"), UiLanguage.T("Приготовили", "Cooked"),
                Field("ingredients", UiLanguage.T("Ингредиенты", "Ingredients"), "multiline"),
                Field("preparation", UiLanguage.T("Приготовление", "Preparation"), "multiline"),
                Field("time", UiLanguage.T("Время приготовления", "Cooking time"), "text"),
                Field("link", UiLanguage.T("Ссылка", "Link"), "url")),
            new CollectionTemplate("movies", UiLanguage.T("Фильмы и сериалы", "Movies and series"), UiLanguage.T("Посмотрели", "Watched"),
                Field("kind", UiLanguage.T("Тип", "Type"), "text"), Field("genre", UiLanguage.T("Жанр", "Genre"), "text"),
                Field("year", UiLanguage.T("Год", "Year"), "text"), Field("platform", UiLanguage.T("Платформа", "Platform"), "text"),
                Field("link", UiLanguage.T("Ссылка", "Link"), "url")),
            new CollectionTemplate("games", UiLanguage.T("Игры", "Games"), UiLanguage.T("Поиграли", "Played"),
                Field("platform", UiLanguage.T("Платформа", "Platform"), "text"), Field("genre", UiLanguage.T("Жанр", "Genre"), "text"),
                Field("link", UiLanguage.T("Ссылка", "Link"), "url"), Field("notes", UiLanguage.T("Заметки", "Notes"), "multiline")),
            new CollectionTemplate("places", UiLanguage.T("Места и досуг", "Places and leisure"), UiLanguage.T("Посетили", "Visited"),
                Field("address", UiLanguage.T("Адрес", "Address"), "text"), Field("price", UiLanguage.T("Стоимость", "Cost"), "text"),
                Field("link", UiLanguage.T("Ссылка", "Link"), "url"), Field("notes", UiLanguage.T("Заметки", "Notes"), "multiline")),
            new CollectionTemplate("books", UiLanguage.T("Книги", "Books"), UiLanguage.T("Прочитали", "Read"),
                Field("author", UiLanguage.T("Автор", "Author"), "text"), Field("genre", UiLanguage.T("Жанр", "Genre"), "text"),
                Field("link", UiLanguage.T("Ссылка", "Link"), "url")),
            new CollectionTemplate("activities", UiLanguage.T("Идеи и занятия", "Ideas and activities"), UiLanguage.T("Выполнено", "Completed"),
                Field("category", UiLanguage.T("Категория", "Category"), "text"), Field("requirements", UiLanguage.T("Необходимые условия", "Requirements"), "multiline"),
                Field("notes", UiLanguage.T("Заметки", "Notes"), "multiline")),
            new CollectionTemplate("shopping", UiLanguage.T("Список покупок", "Shopping list"), UiLanguage.T("Куплено", "Purchased"),
                Field("quantity", UiLanguage.T("Количество", "Quantity"), "text"), Field("notes", UiLanguage.T("Заметки", "Notes"), "multiline")),
            new CollectionTemplate("wishlist", UiLanguage.T("Вишлист", "Wishlist"), UiLanguage.T("Приобретено", "Acquired"),
                Field("link", UiLanguage.T("Ссылка", "Link"), "url"), Field("price", UiLanguage.T("Ориентировочная цена", "Estimated price"), "text"),
                Field("priority", UiLanguage.T("Приоритет", "Priority"), "text"))
            }; }
        }

        internal static CollectionTemplate Find(string key)
        {
            foreach (CollectionTemplate template in All)
                if (template.Key == key) return template;
            return All[0];
        }

        internal static CollectionDefinition Create(string template, string name)
        {
            CollectionTemplate preset = Find(template);
            CollectionDefinition collection = new CollectionDefinition
            {
                Id = Guid.NewGuid().ToString("N"), Name = name,
                Template = preset.Key, ConfirmationLabel = preset.Confirmation
            };
            foreach (CollectionField field in preset.Fields) collection.Fields.Add(field.Copy());
            return collection;
        }
    }

    internal sealed class PastedProductPreview
    {
        public string Title;
        public string Description;
        public string Price;
        public string Brand;
        public string Sku;
        public string SourceUrl;
    }

    // Parses only text explicitly pasted by the user. Does not access Ozon,
    // a browser profile or the network. Results are suggestions requiring review.
    internal static class ProductTextReader
    {
        private const int MaxInputLength = 120000;
        private static readonly Regex PricePattern = new Regex(
            @"(?<![\d])(?<amount>(?:\d{1,3}(?:[ \u00a0\u202f\u2009]\d{3})+|\d{2,8})(?:[.,]\d{1,2})?)\s*₽",
            RegexOptions.CultureInvariant);
        private static readonly Regex SiteLink = new Regex(
            @"https?://(?:www\.)?ozon\.ru/(?:product/[^/\s?]+/?|t/[a-z0-9]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BrandLine = new Regex(
            @"^(?:бренд|производитель|brand)\s*[:—-]\s*(?<value>.+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ArticleLine = new Regex(
            @"^(?:артикул|код товара|sku)\s*(?:ozon)?\s*[:№#—-]\s*(?<value>[\w-]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool LooksLikeNavigation(string line)
        {
            string value = line.ToLowerInvariant();
            if (line.Length < 12 || line.Length > 220) return true;
            string[] nav = {
                "каталог", "поиск", "войти", "корзина", "избранное",
                "доставка", "скидка", "оценка", "отзыв", "оплата", "бонус",
                "купить", "добавить", "покупателей", "продавец", "заказ",
                "выбрать", "рассрочка", "доступно", "баллы", "ozon карта"
            };
            foreach (string word in nav)
                if (value == word || value.StartsWith(word + " ") ||
                    value.StartsWith(word + ":")) return true;
            return PricePattern.IsMatch(line) || SiteLink.IsMatch(line) ||
                line.IndexOf("₽", StringComparison.Ordinal) >= 0;
        }

        private static string Clean(string text, int max)
        {
            if (String.IsNullOrWhiteSpace(text)) return "";
            string value = Regex.Replace(text.Replace('\u200b', ' ').Replace('\u00a0', ' ')
                .Replace('\u202f', ' ').Replace('\u2009', ' '), @"[ \t]+", " ").Trim();
            return value.Length > max ? value.Substring(0, max) : value;
        }

        internal static PastedProductPreview Parse(string clipboardText)
        {
            if (String.IsNullOrWhiteSpace(clipboardText))
                throw new InvalidDataException(UiLanguage.T("Нет текста для распознавания. Скопируй название, цену и описание товара.", "No text to recognize. Copy the product name, price and description."));
            if (clipboardText.Length > MaxInputLength)
                throw new InvalidDataException(UiLanguage.T("Скопировано слишком много текста. Выдели только блок товара.", "Too much text copied. Select only the product block."));

            string normalized = clipboardText.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] raw = normalized.Split('\n');
            List<string> lines = new List<string>();
            foreach (string line in raw)
            {
                string cleaned = Clean(line, 400);
                if (cleaned.Length > 0) lines.Add(cleaned);
            }

            PastedProductPreview result = new PastedProductPreview();
            int firstPriceLine = -1;
            int titleLine = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                Match price = PricePattern.Match(line);
                if (price.Success && result.Price == null)
                {
                    string amount = Clean(price.Groups["amount"].Value, 120);
                    result.Price = amount + " ₽";
                    firstPriceLine = i;
                }
                Match brand = BrandLine.Match(line);
                if (brand.Success && String.IsNullOrWhiteSpace(result.Brand))
                    result.Brand = Clean(brand.Groups["value"].Value, 200);
                Match article = ArticleLine.Match(line);
                if (article.Success && String.IsNullOrWhiteSpace(result.Sku))
                    result.Sku = Clean(article.Groups["value"].Value, 100);
                Match link = SiteLink.Match(line);
                if (link.Success && result.SourceUrl == null)
                    result.SourceUrl = link.Value;
                if (line.StartsWith("Название:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Наименование:", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    string explicitTitle = Clean(line.Substring(colon + 1), 200);
                    if (explicitTitle.Length > 0)
                    {
                        result.Title = explicitTitle;
                        titleLine = i;
                    }
                }
            }

            if (String.IsNullOrEmpty(result.Title))
            {
                // Prefer the heading close to the first price; otherwise fall back
                // to the first plausible line in the user's own selection.
                int start = firstPriceLine < 0 ? 0 : Math.Max(0, firstPriceLine - 8);
                int end = firstPriceLine < 0 ? lines.Count : Math.Min(lines.Count, firstPriceLine + 1);
                for (int i = start; i < end; i++)
                {
                    string line = lines[i];
                    if (LooksLikeNavigation(line)) continue;
                    if (line.Length > 200) continue;
                    if (titleLine < 0 || line.Length > lines[titleLine].Length)
                    {
                        titleLine = i;
                        result.Title = line;
                    }
                }
                if (String.IsNullOrEmpty(result.Title))
                    for (int i = 0; i < lines.Count; i++)
                        if (!LooksLikeNavigation(lines[i]) && lines[i].Length <= 200)
                        {
                            result.Title = lines[i];
                            titleLine = i;
                            break;
                        }
            }

            // Description is taken only from an explicitly marked section, not
            // guessed from arbitrary product-page navigation or seller offers.
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.StartsWith("Описание:", StringComparison.OrdinalIgnoreCase))
                {
                    string inlineValue = Clean(line.Substring(line.IndexOf(':') + 1), 5000);
                    if (inlineValue.Length > 0)
                    {
                        result.Description = inlineValue;
                        break;
                    }
                }
                if (!line.Equals("Описание", StringComparison.OrdinalIgnoreCase) &&
                    !line.Equals("Описание товара", StringComparison.OrdinalIgnoreCase))
                    continue;
                StringBuilder description = new StringBuilder();
                for (int j = i + 1; j < lines.Count && j < i + 20; j++)
                {
                    string next = lines[j];
                    string lowered = next.ToLowerInvariant();
                    if (lowered == "характеристики" || lowered == "отзывы" ||
                        lowered == "вопросы" || lowered == "доставка" ||
                        lowered == "похожие товары" || lowered == "о товаре")
                        break;
                    if (description.Length + next.Length > 1500) break;
                    if (description.Length > 0) description.AppendLine();
                    description.Append(next);
                }
                if (description.Length > 0) result.Description = description.ToString();
                break;
            }
            return result;
        }
    }

    internal static class CollectionStore
    {
        internal static readonly string DirectoryPath = Path.Combine(ConfigStore.DirectoryPath, "Collections");
        internal static readonly string FilePath = Path.Combine(DirectoryPath, "collections.json");
        internal static readonly string ImagesPath = Path.Combine(DirectoryPath, "Images");
        internal const long MaxDocumentBytes = 16L * 1024 * 1024;
        private const long MaxCoverSourceBytes = 6L * 1024 * 1024;
        private const long MaxStoredCoverBytes = 8L * 1024 * 1024;
        private static readonly Regex CoverNamePattern = new Regex(
            "^[a-fA-F0-9]{32}\\.png$", RegexOptions.CultureInvariant);

        internal static void Validate(CollectionDocument document)
        {
            if (document == null || document.Version != 1 || document.Collections == null)
                throw new InvalidDataException(UiLanguage.T("Неподдерживаемый файл подборок.", "Unsupported collections file."));
            if (document.Collections.Count > 200)
                throw new InvalidDataException(UiLanguage.T("Слишком много подборок.", "Too many collections."));
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (CollectionDefinition group in document.Collections)
            {
                if (group == null || String.IsNullOrWhiteSpace(group.Id) || !ids.Add(group.Id) ||
                    String.IsNullOrWhiteSpace(group.Name) || group.Name.Length > 120 ||
                    String.IsNullOrWhiteSpace(group.ConfirmationLabel) || group.ConfirmationLabel.Length > 60 ||
                    group.Fields == null || group.Entries == null ||
                    group.Fields.Count > 40 || group.Entries.Count > 10000)
                    throw new InvalidDataException(UiLanguage.T("Повреждена подборка или её описание.", "Collection or its description is corrupt."));

                HashSet<string> fieldKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (CollectionField field in group.Fields)
                {
                    if (field == null || String.IsNullOrWhiteSpace(field.Key) || field.Key.Length > 80 ||
                        !fieldKeys.Add(field.Key) || String.IsNullOrWhiteSpace(field.Name) ||
                        field.Name.Length > 120 || (field.Type != "text" && field.Type != "multiline" &&
                        field.Type != "url"))
                        throw new InvalidDataException(UiLanguage.T("Некорректное поле подборки.", "Invalid collection field."));
                }
                HashSet<string> entryIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (CollectionEntry entry in group.Entries)
                {
                    if (entry == null || String.IsNullOrWhiteSpace(entry.Id) || !entryIds.Add(entry.Id) ||
                        String.IsNullOrWhiteSpace(entry.Title) || entry.Title.Length > 200 ||
                        entry.Tags == null || entry.Values == null || entry.History == null)
                        throw new InvalidDataException(UiLanguage.T("Некорректная запись подборки.", "Invalid collection entry."));
                    if (entry.Tags.Count > 200 || entry.History.Count > 3000 ||
                        entry.Values.Count > group.Fields.Count)
                        throw new InvalidDataException(UiLanguage.T("Слишком много тегов, полей или событий истории.", "Too many tags, fields or history events."));
                    if (entry.Description != null && entry.Description.Length > 5000)
                        throw new InvalidDataException(UiLanguage.T("Слишком длинное описание записи.", "Entry description too long."));
                    Uri sourceAddress;
                    if (!String.IsNullOrEmpty(entry.SourceUrl) &&
                        (entry.SourceUrl.Length > 2048 ||
                         !Uri.TryCreate(entry.SourceUrl, UriKind.Absolute, out sourceAddress) ||
                         (sourceAddress.Scheme != Uri.UriSchemeHttp &&
                          sourceAddress.Scheme != Uri.UriSchemeHttps)))
                        throw new InvalidDataException(UiLanguage.T("Недопустимая ссылка на товар.", "Invalid product link."));
                    if (entry.CoverFile != null && !ValidCoverFile(entry.CoverFile))
                        throw new InvalidDataException(UiLanguage.T("Небезопасная ссылка на обложку.", "Unsafe cover link."));
                    HashSet<string> valueKeys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (CollectionValue value in entry.Values)
                        if (value == null || !fieldKeys.Contains(value.Key) ||
                            !valueKeys.Add(value.Key) || value.Value == null || value.Value.Length > 10000)
                            throw new InvalidDataException(UiLanguage.T("Некорректные значения дополнительных полей.", "Invalid additional field values."));
                    foreach (string tag in entry.Tags)
                        if (String.IsNullOrWhiteSpace(tag) || tag.Length > 60)
                            throw new InvalidDataException(UiLanguage.T("Некорректный тег записи.", "Invalid entry tag."));
                    foreach (CollectionAction action in entry.History)
                    {
                        DateTime stamp;
                        if (action == null || !DateTime.TryParse(action.AtUtc,
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out stamp) ||
                            String.IsNullOrWhiteSpace(action.Label) || action.Label.Length > 60)
                            throw new InvalidDataException(UiLanguage.T("Некорректная история записи.", "Invalid entry history."));
                    }
                }
            }
        }

        internal static bool ValidCoverFile(string filename)
        {
            return !String.IsNullOrEmpty(filename) &&
                CoverNamePattern.IsMatch(filename);
        }

        internal static string CoverPath(string filename)
        {
            if (!ValidCoverFile(filename)) throw new InvalidDataException(UiLanguage.T("Недопустимое имя обложки.", "Invalid cover filename."));
            return Path.Combine(ImagesPath, filename);
        }

        // Produce a normalized local PNG instead of storing source paths or live web URLs.
        // Copy is created before the corresponding JSON update; callers clean up on write failure.
        private static string SaveCoverPng(Stream source)
        {
            BitmapImage image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1200;
            image.StreamSource = source;
            image.EndInit();
            image.Freeze();

            Directory.CreateDirectory(ImagesPath);
            string filename = Guid.NewGuid().ToString("N") + ".png";
            string destination = CoverPath(filename);
            try
            {
                using (FileStream output = new FileStream(destination, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    PngBitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    encoder.Save(output);
                    output.Flush(true);
                    if (output.Length == 0 || output.Length > MaxStoredCoverBytes)
                        throw new InvalidDataException(UiLanguage.T("Размер сохранённой обложки слишком велик.", "Saved cover size is too large."));
                }
                return filename;
            }
            catch
            {
                try { if (File.Exists(destination)) File.Delete(destination); }
                catch (Exception error) { ConfigStore.Log(error); }
                throw;
            }
        }

        internal static string ImportCoverFile(string source)
        {
            FileInfo info = new FileInfo(source);
            if (!info.Exists) throw new FileNotFoundException(UiLanguage.T("Не найден файл обложки.", "Cover file not found."), source);
            if (info.Length == 0 || info.Length > MaxCoverSourceBytes)
                throw new InvalidDataException(UiLanguage.T("Файл обложки должен быть меньше 6 МБ.", "Cover file must be smaller than 6 MB."));
            using (FileStream input = File.OpenRead(source))
                return SaveCoverPng(input);
        }

        internal static string ImportCoverUrl(string url)
        {
            Uri address;
            if (!Uri.TryCreate(url, UriKind.Absolute, out address) ||
                (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
                throw new InvalidDataException(UiLanguage.T("Нужна ссылка HTTP(S) на изображение.", "An HTTP(S) image link is required."));
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(address);
            request.UserAgent = "AppShelf/2.17";
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            request.AllowAutoRedirect = true;
            request.MaximumAutomaticRedirections = 4;
            using (WebResponse response = request.GetResponse())
            using (Stream input = response.GetResponseStream())
            using (MemoryStream bytes = new MemoryStream())
            {
                if (input == null || response.ContentLength > MaxCoverSourceBytes)
                    throw new InvalidDataException(UiLanguage.T("Изображение слишком велико или недоступно.", "Image is too large or unavailable."));
                byte[] chunk = new byte[16384];
                int read;
                while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (bytes.Length + read > MaxCoverSourceBytes)
                        throw new InvalidDataException(UiLanguage.T("Изображение превышает 6 МБ.", "Image exceeds 6 MB."));
                    bytes.Write(chunk, 0, read);
                }
                if (bytes.Length == 0) throw new InvalidDataException(UiLanguage.T("Получен пустой файл.", "Empty file received."));
                bytes.Position = 0;
                return SaveCoverPng(bytes);
            }
        }

        // Safe only for files created during an uncommitted attempt. Committed
        // covers are preserved for the .bak document until backup policy is finalized.
        internal static void DiscardPreparedCover(string filename)
        {
            if (!ValidCoverFile(filename)) return;
            try
            {
                string path = CoverPath(filename);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        internal static CollectionDocument ReadDocument(Stream stream)
        {
            CollectionDocument document = (CollectionDocument)new DataContractJsonSerializer(
                typeof(CollectionDocument)).ReadObject(stream);
            Validate(document);
            return document;
        }

        private static void NormalizeImported(CollectionDefinition group)
        {
            if (group == null) return;
            group.Id = Guid.NewGuid().ToString("N");
            if (String.IsNullOrWhiteSpace(group.Template)) group.Template = "custom";
            if (String.IsNullOrWhiteSpace(group.ConfirmationLabel)) group.ConfirmationLabel = "Выбрано";
            if (group.Fields == null) group.Fields = new List<CollectionField>();
            if (group.Entries == null) group.Entries = new List<CollectionEntry>();
            foreach (CollectionField field in group.Fields)
            {
                if (field == null) continue;
                if (String.IsNullOrWhiteSpace(field.Key))
                    field.Key = Guid.NewGuid().ToString("N");
                if (String.IsNullOrWhiteSpace(field.Type)) field.Type = "text";
            }
            foreach (CollectionEntry entry in group.Entries)
            {
                if (entry == null) continue;
                entry.Id = Guid.NewGuid().ToString("N");
                if (entry.Tags == null) entry.Tags = new List<string>();
                if (entry.Values == null) entry.Values = new List<CollectionValue>();
                if (entry.History == null) entry.History = new List<CollectionAction>();
                // JSON transfers records but not local binary covers. Full ZIP backups do.
                entry.CoverFile = null;
            }
        }

        internal static List<CollectionDefinition> ImportJson(string filename)
        {
            FileInfo info = new FileInfo(filename);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxDocumentBytes)
                throw new InvalidDataException(UiLanguage.T("JSON должен быть непустым файлом размером до 16 МБ.", "JSON must be a non-empty file up to 16 MB."));
            CollectionImportShape input;
            using (FileStream source = File.OpenRead(filename))
                input = (CollectionImportShape)new DataContractJsonSerializer(
                    typeof(CollectionImportShape)).ReadObject(source);
            if (input == null || (input.Version != 0 && input.Version != 1))
                throw new InvalidDataException(UiLanguage.T("Неподдерживаемая версия подборок.", "Unsupported collections version."));
            List<CollectionDefinition> imported = input.Collections;
            if (imported == null)
            {
                if (String.IsNullOrWhiteSpace(input.Name))
                    throw new InvalidDataException(UiLanguage.T("В JSON нет названия подборки или массива collections.", "JSON has no collection name or collections array."));
                imported = new List<CollectionDefinition>
                {
                    new CollectionDefinition
                    {
                        Name = input.Name, Template = input.Template,
                        ConfirmationLabel = input.ConfirmationLabel,
                        Fields = input.Fields, Entries = input.Entries
                    }
                };
            }
            CollectionDocument candidate = new CollectionDocument { Collections = imported };
            foreach (CollectionDefinition group in candidate.Collections) NormalizeImported(group);
            Validate(candidate);
            return candidate.Collections;
        }

        // For sharing / AI: export one complete text-only collection. Images are
        // intentionally not represented as broken local file references.
        internal static void ExportJson(string filename, CollectionDefinition collection)
        {
            if (collection == null) throw new ArgumentNullException("collection");
            CollectionDefinition portable = collection.Copy();
            foreach (CollectionEntry entry in portable.Entries) entry.CoverFile = null;
            CollectionDocument document = new CollectionDocument();
            document.Collections.Add(portable);
            Validate(document);
            string temporary = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(CollectionDocument)).WriteObject(output, document);
                    output.Flush(true);
                    if (output.Length > MaxDocumentBytes)
                        throw new InvalidDataException(UiLanguage.T("JSON подборки превышает допустимые 16 МиБ.", "Collection JSON exceeds the 16 MiB limit."));
                }
                if (File.Exists(filename)) File.Replace(temporary, filename, null);
                else File.Move(temporary, filename);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        private static CollectionDocument Read(string path)
        {
            FileInfo info = new FileInfo(path);
            if (info.Length > MaxDocumentBytes)
                throw new InvalidDataException(UiLanguage.T("Файл подборок превышает допустимый размер.", "Collections file exceeds the size limit."));
            using (FileStream stream = File.OpenRead(path))
                return ReadDocument(stream);
        }

        // Never silently overwrite damaged existing data with a newly created empty document.
        internal static CollectionDocument Load(out string warning, out bool canSave)
        {
            warning = null; canSave = true;
            if (!File.Exists(FilePath))
            {
                if (!File.Exists(FilePath + ".bak")) return new CollectionDocument();
                canSave = false;
                try
                {
                    warning = UiLanguage.T("Основной collections.json отсутствует. Загружена резервная копия; сохранение отключено.", "Main collections.json is missing. Backup loaded; saving disabled.");
                    return Read(FilePath + ".bak");
                }
                catch (Exception ex)
                {
                    ConfigStore.Log(ex);
                    warning = UiLanguage.T("Файл подборок отсутствует, резервная копия повреждена. Сохранение отключено.", "Collections file is missing and backup is corrupt. Saving disabled.");
                    return new CollectionDocument();
                }
            }
            try { return Read(FilePath); }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                canSave = false;
                warning = UiLanguage.T("Не удалось прочитать Collections\\collections.json. Файл не будет перезаписан. ", "Could not read Collections\\collections.json. The file will not be overwritten. ") +
                    UiLanguage.T("Проверь сохранённый файл и его копию .bak. ", "Check the saved file and its .bak copy. ") + error.Message;
                try
                {
                    if (File.Exists(FilePath + ".bak")) return Read(FilePath + ".bak");
                }
                catch (Exception backupError) { ConfigStore.Log(backupError); }
                return new CollectionDocument();
            }
        }

        internal static void Save(CollectionDocument document)
        {
            Validate(document);
            Directory.CreateDirectory(DirectoryPath);
            string temporary = FilePath + ".tmp";
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(CollectionDocument)).WriteObject(stream, document);
                    stream.Flush(true);
                    // Enforce the same limit on save, reload and ZIP restore.
                    // On rejection only the temporary file is deleted; the
                    // current collections.json and its .bak remain untouched.
                    if (stream.Length > MaxDocumentBytes)
                        throw new InvalidDataException(
                            UiLanguage.T("Подборки занимают более 16 МиБ. Изменения не сохранены; ", "Collections exceed 16 MiB. Changes were not saved; ") +
                            UiLanguage.T("уменьши размер данных или импортируемой подборки.", "reduce the data size or imported collection."));
                }
                if (File.Exists(FilePath)) File.Replace(temporary, FilePath, FilePath + ".bak", true);
                else File.Move(temporary, FilePath);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception ex) { ConfigStore.Log(ex); }
            }
        }
    }
}
