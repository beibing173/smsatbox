import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';

import 'desktop_host.dart';

part 'desktop_views.dart';
part 'desktop_settings.dart';
part 'desktop_widgets.dart';

void main(List<String> args) {
  WidgetsFlutterBinding.ensureInitialized();
  final host = DesktopHostClient(
    dataDirectory: args.length == 2 && args.first == '--data-dir'
        ? args.last
        : null,
  );
  runApp(SmsatDesktop(request: host.request, close: host.close));
}

const desktopVersion = String.fromEnvironment(
  'SMSATBOX_VERSION',
  defaultValue: '4.2.0',
);

enum _Page {
  messages('短信', _messageGlyph),
  calls('来电', _phoneGlyph),
  contacts('通讯录', _contactGlyph),
  devices('设备', _deviceGlyph),
  esim('eSIM', _simGlyph),
  settings('设置', _settingsGlyph);

  const _Page(this.title, this.glyph);

  final String title;
  final Glyph glyph;
}

class SmsatDesktop extends StatefulWidget {
  const SmsatDesktop({
    super.key,
    required this.request,
    this.close,
    this.pollInterval = const Duration(seconds: 5),
    this.autoConnect = true,
  });

  final DesktopRequest request;
  final Future<void> Function()? close;
  final Duration? pollInterval;
  final bool autoConnect;

  @override
  State<SmsatDesktop> createState() => _SmsatDesktopState();
}

class _SmsatDesktopState extends State<SmsatDesktop> {
  final _search = TextEditingController();
  final _rows = <_Page, List<Json>>{};
  Json _snapshot = const {};
  Json _settings = const {};
  Json _esim = const {};
  _Page _page = _Page.messages;
  bool _expanded = true;
  bool _missed = false;
  bool _loading = true;
  bool _refreshing = false;
  bool _refreshNeeded = false;
  bool _busy = false;
  String? _notice;
  bool _error = false;
  Timer? _poll;

  @override
  void initState() {
    super.initState();
    unawaited(_initialize());
    if (widget.pollInterval case final interval?) {
      _poll = Timer.periodic(interval, (_) {
        if (!_busy && _page != _Page.esim)
          unawaited(_refresh(background: true));
      });
    }
  }

  Future<void> _initialize() async {
    await _refresh();
    if (mounted &&
        widget.autoConnect &&
        !_error &&
        _snapshot['online'] != true) {
      await _run('connect', busy: false);
    }
  }

  @override
  void dispose() {
    _poll?.cancel();
    _search.dispose();
    if (widget.close case final close?) unawaited(close());
    super.dispose();
  }

  Future<void> _refresh({bool background = false}) async {
    if (_refreshing) {
      _refreshNeeded |= !background;
      return;
    }
    _refreshing = true;
    final page = _page;
    final missed = _missed;
    try {
      final snapshot = object(await widget.request('snapshot'));
      final Object? data = switch (page) {
        _Page.messages => await widget.request('messages'),
        _Page.calls => await widget.request('calls', {'missedOnly': missed}),
        _Page.contacts => await widget.request('contacts'),
        _Page.settings => await widget.request('settings'),
        _Page.devices || _Page.esim => null,
      };
      if (!mounted) return;
      setState(() {
        _snapshot = snapshot;
        if (_page == page && (page != _Page.calls || missed == _missed)) {
          if (page == _Page.settings) {
            _settings = object(data);
          } else if (data is List) {
            _rows[page] = objects(data);
          }
        }
      });
    } catch (error) {
      if (mounted && (!background || _snapshot.isEmpty))
        _feedback(error, error: true);
    } finally {
      _refreshing = false;
      if (mounted) {
        if (_loading) setState(() => _loading = false);
        if (_refreshNeeded ||
            _page != page ||
            (page == _Page.calls && missed != _missed)) {
          _refreshNeeded = false;
          unawaited(_refresh());
        }
      }
    }
  }

  void _feedback(Object message, {bool error = false}) {
    setState(() {
      _notice = message.toString();
      _error = error;
    });
  }

  void _change(VoidCallback callback) => setState(callback);

  Future<Object?> _run(
    String command, {
    Json payload = const {},
    String? success,
    bool refresh = true,
    bool busy = true,
  }) async {
    if (_busy) return null;
    if (busy) setState(() => _busy = true);
    try {
      final result = await widget.request(command, payload);
      if (!mounted) return null;
      if (success != null && result != false) _feedback(success);
      if (refresh) await _refresh();
      return result;
    } catch (error) {
      if (mounted) _feedback(error, error: true);
      return null;
    } finally {
      if (busy && mounted) setState(() => _busy = false);
    }
  }

  void _select(int index) {
    if (index == _page.index) return;
    setState(() {
      _page = _Page.values[index];
      _notice = null;
      _search.clear();
    });
    unawaited(_refresh());
  }

  @override
  Widget build(BuildContext context) => PrismApp(
    title: 'SMSATBOX',
    locale: const Locale('zh', 'CN'),
    supportedLocales: const [Locale('zh', 'CN')],
    localizationsDelegates: const [
      GlobalWidgetsLocalizations.delegate,
      _ChineseUi.delegate,
    ],
    debugShowCheckedModeBanner: false,
    themeMode: switch (_snapshot['themeMode']) {
      1 => ThemeMode.dark,
      2 => ThemeMode.light,
      _ => ThemeMode.system,
    },
    theme: _lightTheme,
    darkTheme: _darkTheme,
    builder: (context, child) => ViewScope(
      size: MediaQuery.sizeOf(context),
      isMobile: false,
      child: child!,
    ),
    home: Builder(builder: _shell),
  );

  Widget _shell(BuildContext context) {
    final colors = context.colorScheme;
    final online = _snapshot['online'] == true;
    final compact = MediaQuery.sizeOf(context).width < 825;
    return Surface(
      color: SurfaceLevel.page.colorOf(colors),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Surface(
            color: colors.chromeSurface,
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Padding(
                  padding: EdgeInsets.fromLTRB(
                    18,
                    24,
                    _expanded && !compact ? 18 : 0,
                    18,
                  ),
                  child: _expanded && !compact
                      ? Text(
                          'SMSATBOX',
                          style: AppTextStyle.headline.of(
                            context,
                            emphasized: true,
                          ),
                        )
                      : const GlyphIcon(_deviceGlyph, size: 20),
                ),
                Expanded(
                  child: NavigationSidebar(
                    destinations: [
                      for (final page in _Page.values)
                        SidebarDestination(
                          glyph: page.glyph,
                          label: page.title,
                        ),
                    ],
                    selectedIndex: _page.index,
                    expanded: _expanded && !compact,
                    onSelected: _select,
                    onToggle: compact
                        ? null
                        : () => setState(() => _expanded = !_expanded),
                  ),
                ),
              ],
            ),
          ),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(24, 22, 24, 14),
                  child: Wrap(
                    alignment: WrapAlignment.spaceBetween,
                    spacing: 16,
                    runSpacing: 12,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    children: [
                      Text(
                        _page.title,
                        style: AppTextStyle.pageTitle.of(context),
                      ),
                      Wrap(
                        spacing: 8,
                        runSpacing: 8,
                        crossAxisAlignment: WrapCrossAlignment.center,
                        children: [
                          _Pill(online ? '模组已连接' : '模组未连接', active: online),
                          TonalButton(
                            key: const ValueKey('toolbar-refresh'),
                            label: '刷新',
                            onPressed: _busy ? null : () => _refresh(),
                          ),
                          if (_page == _Page.messages)
                            FilledButton(
                              onPressed: _busy ? null : () => _compose(context),
                              child: const Text('写短信'),
                            ),
                        ],
                      ),
                    ],
                  ),
                ),
                if (_busy) const LinearProgressIndicator(),
                if (_notice case final notice?)
                  Padding(
                    padding: const EdgeInsets.fromLTRB(24, 0, 24, 8),
                    child: _Notice(
                      notice,
                      error: _error,
                      onClose: () => setState(() => _notice = null),
                    ),
                  ),
                Expanded(
                  child: _loading
                      ? const Center(
                          child: SizedBox(
                            width: 120,
                            child: LinearProgressIndicator(),
                          ),
                        )
                      : switch (_page) {
                          _Page.messages => _messages(context),
                          _Page.calls => _calls(context),
                          _Page.contacts => _contacts(context),
                          _Page.devices => _devices(context),
                          _Page.esim => _esimView(context),
                          _Page.settings => _settingsView(context),
                        },
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

final _lightTheme = _theme(Brightness.light);
final _darkTheme = _theme(Brightness.dark);

ThemeData _theme(Brightness brightness) => ThemeData(
  colorScheme: ColorScheme.fromSeed(
    seedColor: const Color(0xFF6055B7),
    brightness: brightness,
  ),
  fontFamily: 'Segoe UI',
  fontFamilyFallback: const ['Microsoft YaHei UI', 'Microsoft YaHei'],
);
