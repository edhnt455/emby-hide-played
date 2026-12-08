using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Common;
using Emby.Web.GenericEdit.Elements;
using HidePlayed.Host;
using HidePlayed.Rules;
using MediaBrowser.Model.Attributes;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Events;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Plugins.UI;
using MediaBrowser.Model.Plugins.UI.Views;
using IEditableObject = MediaBrowser.Model.GenericEdit.IEditableObject;

namespace HidePlayed.Ui
{
    internal sealed class SettingsPageController : IPluginUIPageController, IPluginPageSecurity, IHasTabbedUIPages
    {
        private readonly Plugin _plugin;

        public SettingsPageController(Plugin plugin)
        {
            _plugin = plugin;
            PageInfo = new PluginPageInfo
            {
                Name = "hideplayed",
                DisplayName = "已看完隐藏",
                MenuIcon = nameof(IconNames.visibility_off),
                EnableInMainMenu = true,
                IsMainConfigPage = true
            };
            TabPageControllers = new IPluginUIPageController[]
            {
                new ItemsPageController(plugin)
            };
        }

        public PluginPageInfo PageInfo { get; }

        public IReadOnlyList<IPluginUIPageController> TabPageControllers { get; }

        public Task Initialize(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        public Task<IPluginUIView> CreateDefaultPageView()
        {
            return Task.FromResult<IPluginUIView>(new SettingsPageView(_plugin));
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

    internal sealed class SettingsPageView : IPluginPageView, IPluginViewWithOptions
    {
        private readonly Plugin _plugin;
        private readonly object _gate = new object();
        private UserAccount[] _accounts = Array.Empty<UserAccount>();
        private UserScopeDraftSet _drafts = new UserScopeDraftSet(null);
        private Guid _currentUserId;
        private IEditableObject _contentData;

        public SettingsPageView(Plugin plugin)
        {
            _plugin = plugin;
            PluginId = plugin.UiPluginId;
            _contentData = ReloadFromConfig(Guid.Empty);
        }

        public event EventHandler<GenericEventArgs<IPluginUIView>>? UIViewInfoChanged;

        public string Caption => ContentData.EditorTitle;

        public string SubCaption => ContentData.EditorDescription;

        public string PluginId { get; }

        public IEditableObject ContentData
        {
            get => _contentData;
            set => _contentData = value as SettingsEditor
                ?? throw new ArgumentException("设置页的数据不是已看完隐藏的设置。", nameof(value));
        }

        public UserDto? User { get; set; }

        public string? RedirectViewUrl { get; set; }

        public bool ShowSave { get; set; } = true;

        public bool ShowBack { get; set; } = true;

        public bool AllowSave { get; set; } = true;

        public bool AllowBack { get; set; } = true;

        public PluginViewOptions ViewOptions { get; } = new PluginViewOptions();

        public bool IsCommandAllowed(string commandKey)
        {
            return true;
        }

        public Task<IPluginUIView> RunCommand(string itemId, string commandId, string data)
        {
            if (!string.Equals(commandId, SettingsEditor.SelectUserCommand, StringComparison.Ordinal))
            {
                return Task.FromResult<IPluginUIView>(null!);
            }

            lock (_gate)
            {
                var editor = (SettingsEditor)ContentData;
                var accounts = _plugin.Host.Accounts();
                var nextUserId = ResolveTargetUserId(itemId, editor.SelectedUserId, accounts);
                CommitCurrentUser(editor);
                _accounts = accounts;
                if (nextUserId != Guid.Empty && ContainsAccount(_accounts, nextUserId))
                {
                    _currentUserId = nextUserId;
                }
                else
                {
                    _currentUserId = _drafts.DefaultUserId(AccountIds(_accounts));
                }

                ApplyToEditor(editor, editor.Enabled);
            }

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
            bool enabled;
            UserLibraryScope[] pluginScopes;
            Guid preserveUserId;
            lock (_gate)
            {
                var editor = (SettingsEditor)ContentData;
                CommitCurrentUser(editor);
                _accounts = _plugin.Host.Accounts();
                var previousCount = _plugin.Configuration.Users?.Length ?? 0;
                if (!_drafts.TryBuildScopes(AccountIds(_accounts), previousCount > 0, out var scopes, out var message))
                {
                    throw new EmbyUserException(message, null);
                }

                enabled = editor.Enabled;
                pluginScopes = ToPluginScopes(scopes);
                preserveUserId = _currentUserId;
            }

            _plugin.Host.SaveSettings(enabled, pluginScopes);

            lock (_gate)
            {
                _contentData = ReloadFromConfig(preserveUserId);
            }

            UIViewInfoChanged?.Invoke(this, new GenericEventArgs<IPluginUIView>(this));
            return Task.FromResult<IPluginUIView>(this);
        }

        private SettingsEditor ReloadFromConfig(Guid preferredUserId)
        {
            var config = _plugin.Configuration;
            _accounts = _plugin.Host.Accounts();
            _drafts = new UserScopeDraftSet(ToRuleScopes(config.Users));
            _currentUserId = preferredUserId != Guid.Empty && ContainsAccount(_accounts, preferredUserId)
                ? preferredUserId
                : _drafts.DefaultUserId(AccountIds(_accounts));

            var editor = new SettingsEditor();
            ApplyToEditor(editor, config.Enabled);
            return editor;
        }

        private void CommitCurrentUser(SettingsEditor editor)
        {
            if (_currentUserId == Guid.Empty || !ContainsAccount(_accounts, _currentUserId))
            {
                return;
            }

            _drafts.Set(_currentUserId, editor.UserEnabled, SettingsScopeHelpers.ParseIds(editor.LibraryIds));
        }

        private void ApplyToEditor(SettingsEditor editor, bool masterEnabled)
        {
            editor.Enabled = masterEnabled;
            editor.SelectedUserId = _currentUserId == Guid.Empty ? string.Empty : _currentUserId.ToString("D");
            editor.UserOptions = BuildUserOptions(_accounts, _drafts);

            if (_currentUserId == Guid.Empty)
            {
                editor.UserEnabled = false;
                editor.LibraryOptions = new List<EditorSelectOption>();
                editor.LibraryIds = string.Empty;
                return;
            }

            var draft = _drafts.Get(_currentUserId);
            var libraries = _plugin.Host.Libraries(_currentUserId);
            editor.UserEnabled = draft.Enabled;
            editor.LibraryOptions = BuildLibraryOptions(libraries);
            var visibleIds = SettingsScopeHelpers.FilterIds(draft.LibraryIds, ExtractLibraryIds(libraries));
            editor.LibraryIds = SettingsScopeHelpers.JoinIds(visibleIds);
        }

        private Guid ResolveTargetUserId(string itemId, string selectedUserId, UserAccount[] accounts)
        {
            if (Guid.TryParse(itemId, out var fromItem)
                && fromItem != Guid.Empty
                && fromItem != _currentUserId
                && ContainsAccount(accounts, fromItem))
            {
                return fromItem;
            }

            if (Guid.TryParse(selectedUserId, out var fromEditor)
                && fromEditor != Guid.Empty
                && ContainsAccount(accounts, fromEditor))
            {
                return fromEditor;
            }

            if (Guid.TryParse(itemId, out fromItem)
                && fromItem != Guid.Empty
                && ContainsAccount(accounts, fromItem))
            {
                return fromItem;
            }

            return Guid.Empty;
        }

        private static List<EditorSelectOption> BuildUserOptions(UserAccount[] accounts, UserScopeDraftSet drafts)
        {
            var options = new List<EditorSelectOption>(accounts.Length);
            foreach (var account in accounts)
            {
                var draft = drafts.Get(account.Id);
                options.Add(new EditorSelectOption
                {
                    Value = account.Id.ToString("D"),
                    Name = SettingsScopeHelpers.FormatUserOptionLabel(
                        account.Name,
                        account.Id,
                        draft.Enabled,
                        draft.LibraryIds.Length),
                    IsEnabled = true
                });
            }

            return options;
        }

        private static List<EditorSelectOption> BuildLibraryOptions(LibraryChoice[] libraries)
        {
            var options = new List<EditorSelectOption>(libraries.Length);
            foreach (var library in libraries)
            {
                options.Add(new EditorSelectOption
                {
                    Value = library.Id.ToString("D"),
                    Name = library.Label,
                    IsEnabled = true
                });
            }

            return options;
        }

        private static Guid[] ExtractLibraryIds(LibraryChoice[] libraries)
        {
            var ids = new Guid[libraries.Length];
            for (var index = 0; index < libraries.Length; index++)
            {
                ids[index] = libraries[index].Id;
            }

            return ids;
        }

        private static Guid[] AccountIds(UserAccount[] accounts)
        {
            var ids = new Guid[accounts.Length];
            for (var index = 0; index < accounts.Length; index++)
            {
                ids[index] = accounts[index].Id;
            }

            return ids;
        }

        private static bool ContainsAccount(UserAccount[] accounts, Guid userId)
        {
            foreach (var account in accounts)
            {
                if (account.Id == userId)
                {
                    return true;
                }
            }

            return false;
        }

        private static UserLibraries[] ToRuleScopes(UserLibraryScope[]? users)
        {
            if (users == null || users.Length == 0)
            {
                return Array.Empty<UserLibraries>();
            }

            var result = new List<UserLibraries>(users.Length);
            foreach (var user in users)
            {
                if (user != null)
                {
                    result.Add(new UserLibraries(user.UserId, user.LibraryIds));
                }
            }

            return result.ToArray();
        }

        private static UserLibraryScope[] ToPluginScopes(UserLibraries[] scopes)
        {
            var result = new UserLibraryScope[scopes.Length];
            for (var index = 0; index < scopes.Length; index++)
            {
                result[index] = new UserLibraryScope
                {
                    UserId = scopes[index].UserId,
                    LibraryIds = scopes[index].LibraryIds
                };
            }

            return result;
        }
    }

    internal sealed class SettingsEditor : EditableOptionsBase
    {
        public const string SelectUserCommand = "select-user";

        public override string EditorTitle => "已看完隐藏";

        public override string EditorDescription =>
            "打开后，已启用的用户会隐藏已经看完的电影，以及正片全部看完的剧。关闭后只去掉本插件写的隐藏标签，保留记录留着。";

        public override bool FeatureRequiresPremiere => false;

        [DisplayName("总开关")]
        [Description("默认关闭。")]
        public bool Enabled { get; set; }

        [Browsable(false)]
        public List<EditorSelectOption> UserOptions { get; set; } = new List<EditorSelectOption>();

        [DisplayName("用户")]
        [Description("一次选一个用户。切换用户会暂存修改，点保存后一起生效。")]
        [Required]
        [SelectItemsSource(nameof(UserOptions))]
        [AutoPostBack(SelectUserCommand, nameof(SelectedUserId))]
        public string SelectedUserId { get; set; } = string.Empty;

        [DisplayName("启用")]
        [Description("开启后才会处理这个用户；关闭后会清掉该用户的隐藏标签，保留记录留着。")]
        [EnabledCondition(nameof(HasSelectedUser), SimpleCondition.IsTrue)]
        public bool UserEnabled { get; set; }

        [Browsable(false)]
        public List<EditorSelectOption> LibraryOptions { get; set; } = new List<EditorSelectOption>();

        [DisplayName("可访问媒体库")]
        [Description("留空表示这个用户不处理任何库。列表里只显示该用户可访问的媒体库，只会处理其中的电影和剧。")]
        [EditMultilSelect]
        [SelectItemsSource(nameof(LibraryOptions))]
        [EnabledCondition(nameof(UserEnabled), SimpleCondition.IsTrue)]
        public string LibraryIds { get; set; } = string.Empty;

        [Browsable(false)]
        public bool HasSelectedUser => Guid.TryParse(SelectedUserId, out var id) && id != Guid.Empty;
    }
}
