import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart' show ValueListenable;
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';

import 'mobile_api.dart';
import 'mobile_updates.dart';
import 'prism_shell.dart';

part 'mobile_esim.dart';
part 'mobile_appearance.dart';
part 'mobile_about.dart';
part 'mobile_pages.dart';
part 'mobile_motion.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  if (Platform.isAndroid) {
    await SystemChrome.setEnabledSystemUIMode(SystemUiMode.edgeToEdge);
  }
  runApp(const SmsatMobile());
}

const _seed = Color(0xFF6055B7);

enum _LoginMode { account, token, lan }

class SmsatMobile extends StatefulWidget {
  const SmsatMobile({super.key, this.checkUpdate = checkSmsatboxUpdate});

  final Future<MobileRelease> Function() checkUpdate;

  @override
  State<SmsatMobile> createState() => _SmsatMobileState();
}

class _SmsatMobileState extends State<SmsatMobile> with WidgetsBindingObserver {
  final _address = TextEditingController();
  final _username = TextEditingController();
  final _password = TextEditingController();
  final _search = TextEditingController();
  final _shellNavigator = GlobalKey<NavigatorState>();
  MobileApi? _api;
  ThemeMode _theme = ThemeMode.system;
  ColorStyle _colorStyle = ColorStyle.tinted;
  _GlassMode _glass = _GlassMode.standard;
  Color _customAccent = _seed;
  Color? _wallpaperAccent;
  bool _monet = true;
  bool _notifications = true;
  bool _autoCheckUpdate = true;
  bool _checkingUpdate = false;
  MobileRelease? _availableRelease;
  bool _loadingPrefs = true;
  bool _loggingIn = false;
  _LoginMode _loginMode = _LoginMode.account;
  bool _detecting = false;
  _PageMotion _pageMotion = _PageMotion.fade;
  (Color, ColorStyle)? _themeKey;
  late ThemeData _lightTheme;
  late ThemeData _darkTheme;
  bool _working = false;
  bool _loading = false;
  bool _foreground = true;
  int _tab = 0;
  int _mainTab = 0;
  int _loadVersion = 0;
  int _messageTotal = 0;
  int _lastMessage = 0;
  int? _slotFilter;
  String _filter = '';
  String _notice = '';
  String _user = '';
  bool _isError = false;
  Json _stats = {};
  List<Json> _messages = [];
  List<Json> _devices = [];
  List<Json> _esim = [];
  List<Json> _history = [];
  Json? _downloadTask;
  Timer? _poll;
  Timer? _searchDelay;
  WebSocket? _socket;
  bool _openingSocket = false;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    unawaited(_restore());
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _closeSession();
    _address.dispose();
    _username.dispose();
    _password.dispose();
    _search.dispose();
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    if (_foreground && _monet && !_loadingPrefs) {
      unawaited(_refreshWallpaperAccent());
    }
    if (_foreground && _api != null) {
      unawaited(_load());
      unawaited(_watchEvents());
    }
  }

  Future<void> _restore() async {
    try {
      final prefs =
          await mobilePlatform.invokeMapMethod<String, dynamic>('load') ?? {};
      if (!mounted) return;
      _address.text = label(prefs['server_url'], '');
      _username.text = label(prefs['last_username'], '');
      _user = label(prefs['user_name'], '');
      _theme = ThemeMode.values.firstWhere(
        (theme) => theme.name == prefs['theme_mode'],
        orElse: () => ThemeMode.system,
      );
      _notifications = prefs['notify_enabled'] != false;
      _autoCheckUpdate = prefs['auto_check_update'] != false;
      _monet = prefs['monet_enabled'] != false;
      _customAccent = _parseAccent(label(prefs['accent_hex'], '')) ?? _seed;
      final wallpaper = prefs['accent'];
      _wallpaperAccent = wallpaper is int ? Color(wallpaper) : null;
      _colorStyle = ColorStyle.values.firstWhere(
        (style) => style.name == prefs['color_style'],
        orElse: () => ColorStyle.tinted,
      );
      _glass = _GlassMode.values.firstWhere(
        (mode) => mode.name == prefs['glass_mode'],
        orElse: () => _GlassMode.standard,
      );
      _pageMotion = _PageMotion.values.firstWhere(
        (motion) => motion.name == prefs['page_motion'],
        orElse: () => _PageMotion.fade,
      );
      final kind = prefs['server_kind'] == 'lan'
          ? ServerKind.lan
          : ServerKind.center;
      _loginMode = kind == ServerKind.lan ? _LoginMode.lan : _LoginMode.account;
      _lastMessage = prefs['last_message_id'] as int? ?? 0;
      final token = label(prefs['access_token'], '');
      if (token.isNotEmpty && _address.text.isNotEmpty) {
        _api = MobileApi(_address.text, token: token, kind: kind);
        _beginSession();
      }
      if (_autoCheckUpdate) unawaited(_checkForUpdates());
    } catch (error) {
      if (mounted) _feedback(friendlyError(error), error: true);
    } finally {
      if (mounted) setState(() => _loadingPrefs = false);
    }
  }

  Color get _accent =>
      _monet ? _wallpaperAccent ?? _customAccent : _customAccent;

  Future<void> _refreshWallpaperAccent() async {
    try {
      final argb = await mobilePlatform.invokeMethod<int>('wallpaperAccent');
      if (!mounted) return;
      final color = argb == null ? null : Color(argb);
      if (color != _wallpaperAccent) setState(() => _wallpaperAccent = color);
    } on PlatformException {
      // Keep the last wallpaper color if Android cannot read it right now.
    }
  }

  Future<void> _store(Json prefs) =>
      mobilePlatform.invokeMethod<void>('store', prefs);

  void _changeLoginMode(_LoginMode mode) {
    if (_loggingIn || _detecting || _loginMode == mode) return;
    _update(() {
      _loginMode = mode;
      _password.clear();
      _notice = '';
    });
  }

  Future<void> _detectServer() async {
    if (_loggingIn || _detecting) return;
    final entered = _address.text;
    _update(() => _detecting = true);
    try {
      final detected = await MobileApi.detect(entered);
      if (!mounted || entered != _address.text) return;
      _address.text = detected.address;
      final mode = detected.kind == ServerKind.lan
          ? _LoginMode.lan
          : _loginMode == _LoginMode.lan
          ? _LoginMode.account
          : _loginMode;
      _update(() {
        if (_loginMode != mode) _password.clear();
        _loginMode = mode;
      });
      _feedback(detected.kind == ServerKind.lan ? '已识别局域网服务' : '已识别中心服务端');
    } catch (error) {
      if (mounted && entered == _address.text) {
        _feedback(friendlyError(error), error: true);
      }
    } finally {
      if (mounted) _update(() => _detecting = false);
    }
  }

  Future<void> _login() async {
    if (_loggingIn || _detecting) return;
    final mode = _loginMode;
    if (mode != _LoginMode.lan &&
        (_password.text.trim().isEmpty ||
            (mode == _LoginMode.account && _username.text.trim().isEmpty))) {
      _feedback(mode == _LoginMode.token ? '请输入访问令牌' : '请输入账号和密码', error: true);
      return;
    }
    setState(() {
      _notice = '';
      _loggingIn = true;
    });
    MobileApi? candidate;
    try {
      candidate = MobileApi(
        _address.text,
        kind: mode == _LoginMode.lan ? ServerKind.lan : ServerKind.center,
      );
      final user = await candidate.signIn(
        username: _username.text.trim(),
        secret: mode == _LoginMode.token
            ? _password.text.trim()
            : _password.text,
        byToken: mode == _LoginMode.token,
      );
      final server = candidate.endpoint.toString();
      await _store({
        'server_url': server,
        'server_kind': candidate.kind.name,
        'access_token': candidate.token,
        'last_username': _username.text.trim(),
        'user_name': user,
        'last_message_id': 0,
      });
      if (!mounted) return;
      _password.clear();
      _address.text = server;
      setState(() {
        _api = candidate;
        _user = user;
        _tab = 0;
        _mainTab = 0;
        _lastMessage = 0;
      });
      _beginSession();
      if (_notifications && !candidate.isLan) {
        await mobilePlatform.invokeMethod<void>('notificationPermission');
      }
    } catch (error) {
      if (mounted) {
        final hint =
            error is ApiError &&
                (error.status == 404 ||
                    error.status == 401 && error.message == 'unauthorized')
            ? '。可点「检测服务端」确认连接类型'
            : '';
        _feedback(friendlyError(error) + hint, error: true);
      }
    } finally {
      if (_api != candidate) candidate?.close();
      if (mounted) setState(() => _loggingIn = false);
    }
  }

  void _beginSession() {
    _poll?.cancel();
    _poll = Timer.periodic(const Duration(seconds: 30), (_) {
      if (_foreground) {
        unawaited(_load(silent: true));
        unawaited(_watchEvents());
      }
    });
    unawaited(_load());
    unawaited(_watchEvents());
  }

  Future<void> _watchEvents() async {
    final api = _api;
    if (api == null || api.isLan || _openingSocket || _socket != null) return;
    _openingSocket = true;
    try {
      final socket = await api.openEvents();
      if (!mounted || _api != api) {
        await socket.close();
        return;
      }
      _socket = socket;
      socket.pingInterval = const Duration(seconds: 25);
      socket.listen(
        (event) => _onEvent(api, event),
        onDone: () {
          if (_socket == socket) _socket = null;
        },
        onError: (Object _) {
          if (_socket == socket) _socket = null;
        },
        cancelOnError: true,
      );
    } catch (_) {
      // Periodic HTTP refresh remains available if a proxy cannot forward WS.
    } finally {
      _openingSocket = false;
    }
  }

  void _onEvent(MobileApi api, Object? event) {
    if (!mounted || _api != api || event is! String) return;
    final Json data;
    try {
      data = jsonDecode(event) as Json;
    } catch (_) {
      return;
    }
    final type = data['event'];
    if (type == 'connected' || type == 'pong') return;
    if (_tab < 2 && _foreground) unawaited(_load(silent: true));
    if (type == 'new_message') {
      if (data['data'] case {'message': {'id': final int id}}) {
        unawaited(_notifyIfVisible(api, id));
      }
    }
  }

  Future<void> _notifyIfVisible(MobileApi api, int id) async {
    try {
      final response = await api.get('/messages/$id');
      if (_api == api && response['message'] is Json) {
        await _notify(response['message'] as Json);
      }
    } catch (_) {
      // The server may announce a record outside the signed-in account scope.
    }
  }

  Future<void> _notify(Json message) async {
    final id = message['id'];
    if (id is! int || id <= _lastMessage) return;
    _lastMessage = id;
    try {
      await _store({'last_message_id': id});
      if (_notifications) {
        await mobilePlatform.invokeMethod<void>('notify', {
          'id': id,
          'title': label(message['sender'], 'SMSATBOX'),
          'content': label(message['content'], '收到新消息'),
        });
      }
    } on PlatformException {
      // Notification delivery does not affect message sync.
    }
  }

  void _closeSession() {
    _poll?.cancel();
    _searchDelay?.cancel();
    unawaited(_socket?.close());
    _socket = null;
    _api?.close();
    _api = null;
  }

  Future<void> _logout({String notice = ''}) async {
    _closeSession();
    if (mounted) {
      setState(() {
        _notice = notice;
        _isError = notice.isNotEmpty;
        _loading = false;
        _messages = [];
        _devices = [];
        _esim = [];
        _history = [];
        _downloadTask = null;
        _stats = {};
        _slotFilter = null;
        _tab = 0;
        _mainTab = 0;
        _search.clear();
        _filter = '';
      });
    }
    await _store({'access_token': '', 'user_name': '', 'last_message_id': 0});
  }

  void _update(VoidCallback change) => setState(change);

  void _feedback(String message, {bool error = false}) {
    setState(() {
      _notice = message;
      _isError = error;
    });
  }

  void _selectTab(int tab) {
    if (tab == _tab) return;
    _searchDelay?.cancel();
    setState(() {
      _tab = tab;
      if (tab < _mainTabCount) _mainTab = tab;
      _notice = '';
    });
    unawaited(_load());
  }

  Future<void> _load({bool silent = false, bool more = false}) async {
    final api = _api;
    if (api == null || ((silent || more) && _loading)) return;
    final version = ++_loadVersion;
    final tab = _tab;
    setState(() => _loading = true);
    bool current() => mounted && _api == api && version == _loadVersion;
    try {
      switch (tab) {
        case 0:
          final keyword = _search.text.trim();
          final result = await Future.wait([
            api.messages(
              offset: more ? _messages.length : 0,
              kind: _filter,
              slot: _slotFilter,
              keyword: keyword,
            ),
            api.statistics(),
          ]);
          if (!current()) return;
          setState(() {
            final update = rows(result.first['items']);
            _messages = more
                ? {
                    for (final m in [..._messages, ...update]) m['id']: m,
                  }.values.toList()
                : update;
            _messageTotal = result.first['total'] as int? ?? _messages.length;
            _stats = result.last;
          });
        case 1:
          final response = await api.devices();
          if (current()) setState(() => _devices = response);
        case 3:
          final response = await api.get('/esim');
          if (!current()) return;
          setState(() => _esim = rows(response['items']));
          final history = await api.get('/esim/commands', {'limit': '15'});
          if (current()) setState(() => _history = rows(history['items']));
      }
    } catch (error) {
      if (!current()) return;
      if (error is ApiError && error.status == 401) {
        await _logout(notice: '登录已过期，请重新登录');
      } else if (!silent) {
        _feedback(friendlyError(error), error: true);
      }
    } finally {
      if (current()) setState(() => _loading = false);
    }
  }

  Future<void> _perform(
    Future<String> Function(MobileApi api) action, {
    bool reload = true,
  }) async {
    final api = _api;
    if (api == null || _working) return;
    setState(() => _working = true);
    try {
      final notice = await action(api);
      if (!mounted || _api != api) return;
      _feedback(notice);
      if (reload) await _load();
    } catch (error) {
      if (!mounted || _api != api) return;
      if (error is ApiError && error.status == 401) {
        await _logout(notice: '登录已过期，请重新登录');
      } else {
        _feedback(friendlyError(error), error: true);
      }
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final themeKey = (_accent, _colorStyle);
    // ThemeData uses identity. Reuse it until the selected colors change.
    if (themeKey != _themeKey) {
      ThemeData theme(Brightness brightness) => ThemeData(
        colorScheme: ColorScheme.fromSeed(
          seedColor: themeKey.$1,
          style: themeKey.$2,
          brightness: brightness,
        ),
      );
      _themeKey = themeKey;
      _lightTheme = theme(Brightness.light);
      _darkTheme = theme(Brightness.dark);
    }
    return PrismApp(
      title: 'SMSATBOX',
      debugShowCheckedModeBanner: false,
      theme: _lightTheme,
      darkTheme: _darkTheme,
      themeMode: _theme,
      liquidGlass: _glass.quality,
      locale: const Locale('zh', 'CN'),
      supportedLocales: const [Locale('zh', 'CN')],
      localizationsDelegates: const [
        ChineseUi.delegate,
        GlobalWidgetsLocalizations.delegate,
      ],
      builder: (context, child) => ViewScope(
        size: MediaQuery.sizeOf(context),
        isMobile: true,
        child: child!,
      ),
      home: Builder(builder: _appNavigator),
    );
  }
}
