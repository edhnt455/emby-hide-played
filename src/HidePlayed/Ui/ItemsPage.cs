using System;
using System.ComponentModel;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Elements;
using Emby.Web.GenericEdit.Elements.List;
using HidePlayed.Host;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Events;
using IEditableObject = MediaBrowser.Model.GenericEdit.IEditableObject;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Plugins.UI;
using MediaBrowser.Model.Plugins.UI.Views;
using MediaBrowser.Model.Plugins.UI.Views.Enums;

namespace HidePlayed.Ui
{
    internal sealed class ItemsPageController : IPluginUIPageController, IPluginPageSecurity
    {
        private readonly Plugin _plugin;

        public ItemsPageController(Plugin plugin)
        {
            _plugin = plugin;
            PageInfo = new PluginPageInfo
            {
                Name = "hideplayed-items",
                DisplayName = "已隐藏",
                EnableInMainMenu = false,
                IsMainConfigPage = false
            };
        }

        public PluginPageInfo PageInfo { get; }

        public Task Initialize(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        public Task<IPluginUIView> CreateDefaultPageView()
        {
            return Task.FromResult<IPluginUIView>(new ItemsPageView(_plugin));
        }

        public Task CheckIsUserAuthorised(UserDto user, IPluginUIView requestedView)
        {
            if (user?.Policy?.IsAdministrator == true)
            {
                return Task.CompletedTask;
            }

            throw new SecurityException("只有管理员可以打开已看完隐藏。");
        }
    }

    internal sealed class ItemsPageView : IPluginPageView, IPluginViewWithOptions
    {
        private readonly Plugin _plugin;
        private IEditableObject _contentData;

        public ItemsPageView(Plugin plugin)
        {
            _plugin = plugin;
            _contentData = ItemsEditor.Create(plugin);
            PluginId = plugin.UiPluginId;
        }

        public event EventHandler<GenericEventArgs<IPluginUIView>> UIViewInfoChanged;

        public string Caption => ContentData.EditorTitle;

        public string SubCaption => ContentData.EditorDescription;

        public string PluginId { get; }

        public IEditableObject ContentData
        {
            get => _contentData;
            set => _contentData = value as ItemsEditor
                ?? throw new ArgumentException("项目页的数据不是已看完隐藏的列表。", nameof(value));
        }

        public UserDto User { get; set; }

        public string RedirectViewUrl { get; set; }

        public bool ShowSave { get; set; }

        public bool ShowBack { get; set; } = true;

        public bool AllowSave { get; set; }

        public bool AllowBack { get; set; } = true;

        public PluginViewOptions ViewOptions { get; } = new PluginViewOptions();

        public bool IsCommandAllowed(string commandKey)
        {
            return true;
        }

        public Task<IPluginUIView> RunCommand(string itemId, string commandId, string data)
        {
            if (!TryParse(commandId, data, itemId, out var action, out var userId, out var mediaId))
            {
                return Task.FromResult<IPluginUIView>(null);
            }

            var editor = (ItemsEditor)ContentData;
            if (action == "refresh")
            {
                editor.Reload(_plugin);
                UIViewInfoChanged?.Invoke(this, new GenericEventArgs<IPluginUIView>(this));
                return Task.FromResult<IPluginUIView>(this);
            }

            string title;
            string message;
            if (action == "restore")
            {
                title = "恢复结果";
                message = _plugin.Host.Restore(userId, mediaId);
            }
            else if (action == "rehide")
            {
                title = "隐藏结果";
                message = _plugin.Host.Rehide(userId, mediaId);
            }
            else
            {
                return Task.FromResult<IPluginUIView>(null);
            }

            editor.Reload(_plugin);
            if (!string.IsNullOrEmpty(message))
            {
                return Task.FromResult<IPluginUIView>(new NoticeDialogView(_plugin.UiPluginId, title, message));
            }

            UIViewInfoChanged?.Invoke(this, new GenericEventArgs<IPluginUIView>(this));
            return Task.FromResult<IPluginUIView>(this);
        }

        public Task Cancel()
        {
            return Task.CompletedTask;
        }

        public void OnDialogResult(IPluginUIView dialogView, bool completedOk, object data)
        {
        }

        public Task<IPluginUIView> OnSaveCommand(string itemId, string commandId, string data)
        {
            return Task.FromResult<IPluginUIView>(null);
        }

        private static bool TryParse(
            string commandId,
            string data,
            string itemId,
            out string action,
            out Guid userId,
            out Guid mediaId)
        {
            var candidates = new[] { commandId, data, itemId };
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrEmpty(candidate))
                {
                    continue;
                }

                if (candidate == "refresh")
                {
                    action = "refresh";
                    userId = Guid.Empty;
                    mediaId = Guid.Empty;
                    return true;
                }

                var parts = candidate.Split('|');
                if (parts.Length == 3
                    && (parts[0] == "restore" || parts[0] == "rehide")
                    && Guid.TryParse(parts[1], out userId)
                    && Guid.TryParse(parts[2], out mediaId))
                {
                    action = parts[0];
                    return true;
                }
            }

            action = null;
            userId = Guid.Empty;
            mediaId = Guid.Empty;
            return false;
        }
    }

    internal sealed class ItemsEditor : EditableOptionsBase
    {
        public override string EditorTitle => "已隐藏";

        public override string EditorDescription =>
            "恢复后播放记录还在，并留在库里。再次隐藏会删掉保留记录；如果现在仍是看完状态，会马上隐藏。季和集不打标签，剧隐藏时它们一起消失。";

        public override bool FeatureRequiresPremiere => false;

        public ButtonItem RefreshButton { get; set; } = new ButtonItem
        {
            Caption = "刷新",
            CommandId = "refresh",
            Data1 = "refresh"
        };

        [DisplayName("项目")]
        public GenericItemList Items { get; set; } = new GenericItemList();

        public static ItemsEditor Create(Plugin plugin)
        {
            var editor = new ItemsEditor();
            editor.Reload(plugin);
            return editor;
        }

        public void Reload(Plugin plugin)
        {
            var listed = plugin.Host.ListRows();
            Items = new GenericItemList();
            var rows = listed.Rows ?? Array.Empty<ListedItem>();
            foreach (var row in rows)
            {
                Items.Add(ToRow(row));
            }

            if (listed.Total > rows.Length)
            {
                Items.Add(new GenericListItem
                {
                    PrimaryText = "还有 " + (listed.Total - rows.Length) + " 项没有显示",
                    SecondaryText = "列表最多显示 500 项"
                });
            }

            if (Items.Count == 0)
            {
                Items.Add(new GenericListItem
                {
                    PrimaryText = "现在没有已隐藏或留在库里的电影和剧。"
                });
            }
        }

        private static GenericListItem ToRow(ListedItem row)
        {
            var action = row.Hidden ? "restore" : "rehide";
            var token = action + "|" + row.UserId.ToString("D") + "|" + row.ItemId.ToString("D");
            var year = row.Year.HasValue ? row.Year.Value.ToString() : string.Empty;
            var where = string.IsNullOrEmpty(row.Library) ? string.Empty : "，" + row.Library;
            var item = new GenericListItem
            {
                PrimaryText = row.Name,
                SecondaryText = row.UserName + "，" + (row.Hidden ? "已隐藏" : "留在库里") + "，" + row.Kind
                    + (year.Length == 0 ? string.Empty : "，" + year)
                    + where
            };
            var button = new ButtonItem
            {
                Caption = row.Hidden ? "恢复" : "再次隐藏",
                CommandId = token,
                Data1 = token,
                ConfirmationPrompt = row.Hidden
                    ? "恢复后会留在媒体库里，播放记录保留。"
                    : "如果现在仍是看完状态，会马上隐藏。"
            };
            item.Button1 = button;
            return item;
        }
    }

    internal sealed class NoticeDialogView : IPluginDialogView, IPluginViewWithOptions
    {
        private IEditableObject _contentData;

        public NoticeDialogView(string pluginId, string title, string message)
        {
            PluginId = pluginId;
            _contentData = new NoticeEditor(title, message);
            ViewOptions = new PluginViewOptions
            {
                DialogSize = DialogSize.AutoFit,
                OKButtonCaption = "确定"
            };
        }

        public event EventHandler<GenericEventArgs<IPluginUIView>> UIViewInfoChanged
        {
            add { }
            remove { }
        }

        public string Caption => ContentData.EditorTitle;

        public string SubCaption => ContentData.EditorDescription;

        public string PluginId { get; }

        public IEditableObject ContentData
        {
            get => _contentData;
            set => _contentData = value as NoticeEditor ?? _contentData;
        }

        public UserDto? User { get; set; }

        public string? RedirectViewUrl { get; set; }

        public bool ShowDialogFullScreen => false;

        public bool AllowOk { get; set; } = true;

        public bool AllowCancel { get; set; } = true;

        public PluginViewOptions ViewOptions { get; }

        public bool IsCommandAllowed(string commandKey)
        {
            return true;
        }

        public Task<IPluginUIView> RunCommand(string itemId, string commandId, string data)
        {
            return Task.FromResult<IPluginUIView>(null!);
        }

        public Task Cancel()
        {
            return Task.CompletedTask;
        }

        public void OnDialogResult(IPluginUIView dialogView, bool completedOk, object data)
        {
        }

        public Task OnCancelCommand()
        {
            return Task.CompletedTask;
        }

        public Task OnOkCommand(string providerId, string commandId, string data)
        {
            return Task.CompletedTask;
        }
    }

    internal sealed class NoticeEditor : EditableOptionsBase
    {
        private readonly string _title = "提示";

        public NoticeEditor()
        {
        }

        public NoticeEditor(string title, string message)
        {
            if (!string.IsNullOrEmpty(title))
            {
                _title = title;
            }

            Message = new LabelItem(message ?? string.Empty);
        }

        public override string EditorTitle => _title;

        public override string EditorDescription => string.Empty;

        public override bool FeatureRequiresPremiere => false;

        [DisplayName("")]
        public LabelItem Message { get; set; } = new LabelItem(string.Empty);
    }
}
