import 'dart:ui' as ui;

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:smsatbox_mobile/main.dart';
import 'package:smsatbox_mobile/mobile_api.dart';
import 'package:smsatbox_mobile/mobile_updates.dart';
import 'package:smsatbox_mobile/prism_shell.dart';

void main() {
  testWidgets(
    'About checks releases, remembers the startup setting and opens links',
    (tester) async {
      tester.view.physicalSize = const Size(390, 844);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      final opened = <String>[];
      var autoCheck = true;
      var checks = 0;
      Future<MobileRelease> checkUpdate() async => switch (++checks) {
        1 || 2 => MobileRelease('v4.1.0'),
        3 => MobileRelease('v4.10.1'),
        _ => throw StateError('Network unavailable'),
      };
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(mobilePlatform, (call) async {
            if (call.method == 'load') {
              return {
                'server_url': 'http://127.0.0.1:1',
                'access_token': 'test-token',
                'server_kind': 'lan',
                'auto_check_update': autoCheck,
              };
            }
            if (call.method == 'store') {
              autoCheck =
                  (call.arguments as Map)['auto_check_update'] as bool? ??
                  autoCheck;
            }
            if (call.method == 'openUrl') {
              opened.add((call.arguments as Map)['url'] as String);
            }
            return null;
          });
      await tester.pumpWidget(SmsatMobile(checkUpdate: checkUpdate));
      await tester.pumpAndSettle();
      expect(checks, 1);
      await tester.tap(find.text('设置').last);
      await tester.pumpAndSettle();
      await tester.ensureVisible(find.text('关于'));
      expect(
        find.ancestor(
          of: find.text('关于'),
          matching: find.byType(DecorationListItem),
        ),
        findsOneWidget,
      );
      await tester.tap(find.text('关于'));
      await tester.pumpAndSettle();

      final about = find.byKey(const PageStorageKey('about'));
      expect(about, findsOneWidget);
      expect(find.text('SMSATBOX'), findsOneWidget);
      expect(find.text('v$appVersion'), findsOneWidget);
      expect(find.text('更多'), findsOneWidget);
      expect(find.textContaining('贡献者'), findsNothing);
      expect(find.text('更新渠道'), findsNothing);
      expect(find.text('查看上游版本'), findsNothing);
      expect(
        find.descendant(of: about, matching: find.byType(DecorationListItem)),
        findsNWidgets(3),
      );
      expect(
        find.descendant(of: about, matching: find.byType(Image)),
        findsOneWidget,
      );

      await tester.tap(find.text('自动检查更新'));
      await tester.pumpAndSettle();
      expect(autoCheck, isFalse);
      expect(tester.widget<Switch>(find.byType(Switch)).value, isFalse);
      await tester.tap(find.text('项目'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('UI'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('检查更新'));
      await tester.pumpAndSettle();
      expect(find.text('已是最新版本'), findsOneWidget);
      await tester.tap(find.text('确定'));
      await tester.pumpAndSettle();
      expect(opened, hasLength(2));

      await tester.tap(find.text('检查更新'));
      await tester.pumpAndSettle();
      expect(find.text('发现新版本'), findsOneWidget);
      expect(find.textContaining('最新版本 v4.10.1'), findsOneWidget);
      await tester.tap(find.text('查看发布详情'));
      await tester.pumpAndSettle();
      expect(opened, [
        'https://github.com/beibing173/smsatbox',
        'https://github.com/chen08209/prism_ui',
        'https://github.com/beibing173/smsatbox/releases/tag/v4.10.1',
      ]);

      await tester.tap(find.text('检查更新'));
      await tester.pumpAndSettle();
      expect(find.text('检查更新失败'), findsOneWidget);
      await tester.tap(find.text('确定'));
      await tester.pumpAndSettle();
      expect(checks, 4);

      await tester.pumpWidget(const SizedBox.shrink());
      await tester.pumpAndSettle();
      await tester.pumpWidget(SmsatMobile(checkUpdate: checkUpdate));
      await tester.pumpAndSettle();
      expect(checks, 4);
      expect(tester.takeException(), isNull);
    },
  );

  testWidgets(
    'the glass toolbar paints the refresh arrow with a hollow center',
    (tester) async {
      await tester.pumpWidget(
        PrismApp(
          liquidGlass: LiquidGlassQuality.standard,
          builder: (context, child) => ViewScope(
            size: MediaQuery.sizeOf(context),
            isMobile: true,
            child: child!,
          ),
          home: MobileScaffold(
            title: '设备',
            body: (_) => const SizedBox.shrink(),
            actions: [
              AppBarActionButton(
                data: IconButtonData(
                  glyph: AppGlyphs.refresh,
                  tooltip: '刷新',
                  onPressed: () {},
                ),
              ),
            ],
          ),
        ),
      );
      await tester.pumpAndSettle();
      final iconCanvas = find.byWidgetPredicate(
        (widget) =>
            widget is CustomPaint &&
            widget.painter is GlyphPainter &&
            (widget.painter! as GlyphPainter).glyph == AppGlyphs.refresh,
      );
      final painter =
          tester.widget<CustomPaint>(iconCanvas).painter! as GlyphPainter;
      expect(painter.fill, 1);
      await tester.runAsync(() async {
        final recorder = ui.PictureRecorder();
        painter.paint(Canvas(recorder), const Size(24, 24));
        final picture = recorder.endRecording();
        try {
          final bitmap = await picture.toImage(24, 24);
          try {
            final pixels = (await bitmap.toByteData(
              format: ui.ImageByteFormat.rawRgba,
            ))!;
            int alphaAt(int x, int y) => pixels.getUint8((y * 24 + x) * 4 + 3);
            expect(alphaAt(12, 12), 0);
            expect(alphaAt(4, 12), greaterThan(160));
          } finally {
            bitmap.dispose();
          }
        } finally {
          picture.dispose();
        }
      });
    },
  );

  testWidgets('Android login fits the screen and supports a token', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(360, 720);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(mobilePlatform, (call) async {
          if (call.method == 'load') return <String, dynamic>{};
          return null;
        });
    await tester.pumpWidget(const SmsatMobile());
    await tester.pumpAndSettle();
    expect(find.text('连接 SMSATBOX 服务端'), findsOneWidget);
    expect(find.byType(TextField), findsNWidgets(3));
    await tester.tap(find.text('访问令牌'));
    await tester.pumpAndSettle();
    expect(find.byType(TextField), findsNWidgets(2));
    await tester.tap(find.text('连接'));
    await tester.pumpAndSettle();
    expect(find.text('请输入访问令牌'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('restored session can open device and eSIM screens', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(390, 844);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(mobilePlatform, (call) async {
          if (call.method == 'load') {
            return {
              'server_url': 'http://127.0.0.1:1',
              'access_token': 'test-token',
              'user_name': 'test-user',
            };
          }
          return null;
        });
    await tester.pumpWidget(const SmsatMobile());
    await tester.pumpAndSettle();
    expect(find.text('写短信'), findsOneWidget);
    expect(
      tester.widget<AppBar>(find.byType(AppBar).first).titleTextStyle?.fontSize,
      24,
    );
    final originalTheme = tester.widget<PrismApp>(find.byType(PrismApp)).theme;
    await tester.tap(find.text('设备').last);
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 80));
    expect(
      tester.widget<PrismApp>(find.byType(PrismApp)).theme,
      same(originalTheme),
    );
    final messages = find.byKey(const PageStorageKey('messages'));
    final devices = find.byKey(const PageStorageKey('devices'));
    expect(
      tester.getTopLeft(devices).dx,
      closeTo(tester.getTopLeft(messages).dx, 1),
    );
    final movingPage = find
        .ancestor(of: devices, matching: find.byType(SnapshotWidget))
        .first;
    expect(
      tester.widget<SnapshotWidget>(movingPage).controller.allowSnapshotting,
      isTrue,
    );
    await tester.pumpAndSettle();
    expect(find.text('当前账号下没有设备'), findsOneWidget);
    await tester.tap(find.text('设置').last);
    await tester.pumpAndSettle();
    await tester.scrollUntilVisible(
      find.text('eSIM 管理'),
      120,
      scrollable: find
          .descendant(
            of: find.byKey(const PageStorageKey('settings')),
            matching: find.byType(Scrollable),
          )
          .first,
    );
    await Scrollable.ensureVisible(
      tester.element(find.text('eSIM 管理')),
      alignment: .35,
    );
    await tester.pumpAndSettle();
    await tester.tap(find.text('eSIM 管理'));
    await tester.pumpAndSettle();
    expect(find.text('没有可见的 eUICC 卡'), findsOneWidget);
    final detail = tester.element(find.text('没有可见的 eUICC 卡'));
    expect(ModalRoute.of(detail), isA<CardPageRoute<void>>());
    await tester.binding.handlePopRoute();
    await tester.pumpAndSettle();
    expect(find.text('没有可见的 eUICC 卡'), findsNothing);
    expect(find.byType(NavigationDock), findsOneWidget);
    await tester.pumpWidget(const SizedBox.shrink());
    await tester.pump(const Duration(seconds: 12));
    expect(tester.takeException(), isNull);
  });

  testWidgets(
    'detail toolbar stays above scrolling content and clears the status bar',
    (tester) async {
      tester.view.physicalSize = const Size(390, 780);
      tester.view.devicePixelRatio = 1;
      tester.view.padding = const FakeViewPadding(top: 32, bottom: 20);
      tester.view.viewPadding = const FakeViewPadding(top: 32, bottom: 20);
      addTearDown(tester.view.reset);
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(mobilePlatform, (call) async {
            if (call.method == 'load') return <String, dynamic>{};
            return null;
          });
      await tester.pumpWidget(const SmsatMobile());
      await tester.pumpAndSettle();
      await tester.ensureVisible(find.text('外观'));
      await tester.tap(find.text('外观'));
      await tester.pumpAndSettle();
      final appBar = find.byType(AppBar);
      final preview = find.text('主题预览');
      final title = find.text('外观');
      final back = find.byWidgetPredicate(
        (widget) => widget is AppBarActionButton && widget.data.tooltip == '返回',
      );
      expect(find.byType(FloatingHeader), findsOneWidget);
      expect(tester.widget<AppBar>(appBar).titleTextStyle?.fontSize, 17);
      final barBottom = tester.getRect(appBar).bottom;
      final titleTop = tester.getTopLeft(title).dy;
      final backRect = tester.getRect(back);
      expect(backRect.top, greaterThanOrEqualTo(32));
      expect(backRect.width, closeTo(44, 1));
      expect(tester.getTopLeft(preview).dy, greaterThan(barBottom));
      await tester.drag(
        find.byKey(const PageStorageKey('appearance')),
        const Offset(0, -115),
      );
      await tester.pumpAndSettle();
      expect(tester.getTopLeft(title).dy, closeTo(titleTop, 1));
      expect(tester.getTopLeft(preview).dy, lessThan(barBottom));
      await tester.tap(back);
      await tester.pumpAndSettle();
      expect(find.text('连接 SMSATBOX 服务端'), findsOneWidget);
      expect(tester.takeException(), isNull);
    },
  );

  testWidgets('appearance is applied before login and restored on restart', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(390, 844);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final preferences = <String, dynamic>{'accent': 0xFF56712E};
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(mobilePlatform, (call) async {
          if (call.method == 'load') return preferences;
          if (call.method == 'store') {
            preferences.addAll(
              Map<String, dynamic>.from(call.arguments as Map),
            );
          }
          return null;
        });
    PrismApp app() => tester.widget<PrismApp>(find.byType(PrismApp));
    await tester.pumpWidget(const SmsatMobile());
    await tester.pumpAndSettle();
    expect(app().liquidGlass, LiquidGlassQuality.standard);
    await tester.tap(find.text('外观'));
    await tester.pumpAndSettle();
    expect(find.text('主题预览'), findsOneWidget);
    expect(
      find.ancestor(of: find.text('主题预览'), matching: find.byType(LiquidGlass)),
      findsOneWidget,
    );
    await tester.tap(find.text('高质量'));
    await tester.pumpAndSettle();
    expect(app().liquidGlass, LiquidGlassQuality.ultra);
    await tester.tap(find.text('关闭'));
    await tester.pumpAndSettle();
    expect(app().liquidGlass, isNull);
    expect(
      find.ancestor(of: find.text('主题预览'), matching: find.byType(LiquidGlass)),
      findsNothing,
    );
    await tester.tap(find.text('深色'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('柔和'));
    await tester.pumpAndSettle();
    await tester.scrollUntilVisible(find.text('自定义 #6055B7'), 150);
    await tester.ensureVisible(find.text('自定义 #6055B7'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('自定义 #6055B7'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(EditableText), '#245569');
    await tester.tap(find.text('应用'));
    await tester.pumpAndSettle();
    expect(preferences['glass_mode'], 'off');
    expect(preferences['color_style'], 'soft');
    expect(preferences['accent_hex'], '#245569');
    expect(preferences['monet_enabled'], isFalse);
    await tester.pumpWidget(const SizedBox.shrink());
    await tester.pumpWidget(const SmsatMobile());
    await tester.pumpAndSettle();
    expect(app().themeMode, ThemeMode.dark);
    expect(app().liquidGlass, isNull);
    expect(
      app().theme!.colorScheme.primary,
      ColorScheme.fromSeed(
        seedColor: const Color(0xFF245569),
        style: ColorStyle.soft,
      ).primary,
    );
    expect(tester.takeException(), isNull);
  });

  testWidgets('slide mode animates dock taps but ignores horizontal drags', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(390, 844);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(mobilePlatform, (call) async {
          if (call.method == 'load') {
            return {
              'server_url': 'http://127.0.0.1:1',
              'access_token': 'test-token',
              'page_motion': 'slide',
              'server_kind': 'lan',
            };
          }
          return null;
        });
    await tester.pumpWidget(const SmsatMobile());
    await tester.pumpAndSettle();
    await tester.tap(find.text('设备').last);
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 70));
    final devices = find.byKey(const PageStorageKey('devices'));
    final initialX = tester.getTopLeft(devices).dx;
    await tester.pumpAndSettle();
    final restingX = tester.getTopLeft(devices).dx;
    expect(initialX, greaterThan(restingX));
    final drag = await tester.startGesture(
      tester.getTopLeft(devices) + const Offset(45, 240),
    );
    await drag.moveBy(const Offset(45, 0));
    await drag.moveBy(const Offset(80, 0));
    await tester.pump();
    expect(tester.getTopLeft(devices).dx, closeTo(restingX, 1));
    await drag.moveBy(const Offset(120, 0));
    await drag.up();
    await tester.pumpAndSettle();
    await tester.flingFrom(
      tester.getTopLeft(devices) + const Offset(320, 240),
      const Offset(-195, 0),
      950,
    );
    await tester.pumpAndSettle();
    expect(
      tester.widget<NavigationDock>(find.byType(NavigationDock)).selectedIndex,
      1,
    );
    expect(find.text('当前账号下没有设备'), findsOneWidget);
    await tester.tap(find.text('设置').last);
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 65));
    await tester.tapAt(tester.getCenter(find.text('消息').last));
    await tester.pumpAndSettle();
    expect(
      tester.widget<NavigationDock>(find.byType(NavigationDock)).selectedIndex,
      0,
    );
    expect(find.text('写短信'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });
}
