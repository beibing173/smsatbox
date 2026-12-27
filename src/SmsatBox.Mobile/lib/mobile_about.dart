part of 'main.dart';

const _aboutTab = 5;
const _uiUrl = 'https://github.com/chen08209/prism_ui';
const _launcherIcon = 'android/app/src/main/res/mipmap-xxxhdpi/ic_launcher.png';

const _aboutInfoGlyph = Glyph([
  GlyphCircle(12, 12, 9, role: GlyphRole.line),
  GlyphCircle(12, 8, 1, role: GlyphRole.line, solid: true),
  GlyphPolyline([
    GlyphVertex(12, 11.5),
    GlyphVertex(12, 16),
  ], role: GlyphRole.line),
]);

const _projectGlyph = Glyph([
  GlyphPolyline([
    GlyphVertex(8, 6),
    GlyphVertex(3, 12),
    GlyphVertex(8, 18),
  ], role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(16, 6),
    GlyphVertex(21, 12),
    GlyphVertex(16, 18),
  ], role: GlyphRole.line),
]);

const _layersGlyph = Glyph([
  GlyphPolyline(
    [
      GlyphVertex(3, 8),
      GlyphVertex(12, 3),
      GlyphVertex(21, 8),
      GlyphVertex(12, 13),
    ],
    closed: true,
    role: GlyphRole.line,
  ),
  GlyphPolyline([
    GlyphVertex(3, 12),
    GlyphVertex(12, 17),
    GlyphVertex(21, 12),
  ], role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(3, 16),
    GlyphVertex(12, 21),
    GlyphVertex(21, 16),
  ], role: GlyphRole.line),
]);

const _externalGlyph = Glyph([
  GlyphPolyline([
    GlyphVertex(10, 5),
    GlyphVertex(5, 5, 2),
    GlyphVertex(5, 19, 2),
    GlyphVertex(19, 19, 2),
    GlyphVertex(19, 14),
  ], role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(13, 5),
    GlyphVertex(19, 5),
    GlyphVertex(19, 11),
  ], role: GlyphRole.line),
  GlyphPolyline([
    GlyphVertex(11, 13),
    GlyphVertex(19, 5),
  ], role: GlyphRole.line),
]);

extension _MobileAbout on _SmsatMobileState {
  Widget _aboutPage(BuildContext context) => SectionsView(
    key: const PageStorageKey('about'),
    bottom: 32,
    children: [
      ..._pageNotices(context, _aboutTab),
      _AboutHero(
        checkingUpdate: _checkingUpdate,
        availableRelease: _availableRelease,
        onCheckUpdate: () => _checkForUpdates(context: context),
      ),
      generateSection(
        title: '更新',
        items: [
          DecorationListItem(
            leading: const _AboutBadge(AppGlyphs.refresh),
            title: const Text('自动检查更新'),
            trailing: Switch(value: _autoCheckUpdate, onChanged: _setAutoCheck),
            onPressed: () => _setAutoCheck(!_autoCheckUpdate),
          ),
        ],
      ),
      generateSection(
        title: '更多',
        items: [
          _AboutLink(
            glyph: _projectGlyph,
            title: '项目',
            label: 'github.com/$updateRepository',
            onPressed: () => _openAboutUrl(projectUrl),
          ),
          _AboutLink(
            glyph: _layersGlyph,
            title: 'UI',
            label: 'github.com/chen08209/prism_ui',
            onPressed: () => _openAboutUrl(_uiUrl),
          ),
        ],
      ),
    ],
  );

  void _setAutoCheck(bool value) {
    _update(() => _autoCheckUpdate = value);
    unawaited(_savePreference({'auto_check_update': value}));
  }

  Future<void> _checkForUpdates({BuildContext? context}) async {
    if (_checkingUpdate) return;
    _update(() => _checkingUpdate = true);
    MobileRelease? newer;
    var failed = false;
    try {
      final release = await widget.checkUpdate();
      if (release.isNewerThan(appVersion)) newer = release;
    } catch (_) {
      failed = true;
    }
    if (!mounted) return;
    _update(() {
      _checkingUpdate = false;
      if (!failed) _availableRelease = newer;
    });
    if (context == null || !context.mounted || _tab != _aboutTab) return;

    final title = failed
        ? '检查更新失败'
        : newer == null
        ? '已是最新版本'
        : '发现新版本';
    final message = failed
        ? '暂时无法获取发布信息，请稍后重试。'
        : newer == null
        ? '当前版本 v$appVersion'
        : '当前版本 v$appVersion\n最新版本 ${newer.tag}';
    final releaseUrl = newer?.releaseUrl;
    final openRelease = await showFloatingDialog<bool>(
      context: context,
      child: Builder(
        builder: (dialogContext) => AlertDialog(
          title: title,
          child: Text(message),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext),
              child: Text(releaseUrl == null ? '确定' : '稍后'),
            ),
            if (releaseUrl != null)
              TextButton(
                onPressed: () => Navigator.pop(dialogContext, true),
                child: const Text('查看发布详情'),
              ),
          ],
        ),
      ),
    );
    if (openRelease == true && releaseUrl != null && mounted) {
      await _openAboutUrl(releaseUrl);
    }
  }

  Future<void> _openAboutUrl(String url) async {
    try {
      await mobilePlatform.invokeMethod<void>('openUrl', {'url': url});
    } catch (error) {
      if (mounted) _feedback(friendlyError(error), error: true);
    }
  }
}

class _AboutHero extends StatelessWidget {
  const _AboutHero({
    required this.checkingUpdate,
    required this.availableRelease,
    required this.onCheckUpdate,
  });

  final bool checkingUpdate;
  final MobileRelease? availableRelease;
  final VoidCallback onCheckUpdate;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    final raised = context.raisedSurfaceLevel.colorOf(colors);
    return Padding(
      padding: const EdgeInsets.only(top: infoSectionSpacing),
      child: Column(
        children: [
          DecoratedBox(
            decoration: ShapeDecoration(
              color: raised,
              shape: AppShape.all(AppCorner.fit(96)),
            ),
            child: Padding(
              padding: const EdgeInsets.all(14),
              child: Image.asset(
                _launcherIcon,
                width: 68,
                height: 68,
                excludeFromSemantics: true,
              ),
            ),
          ),
          const SizedBox(height: 20),
          Text(
            'SMSATBOX',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 10),
          Wrap(
            alignment: WrapAlignment.center,
            runSpacing: 8,
            spacing: 8,
            children: [
              _AboutPill(
                'v$appVersion',
                color: colors.primary,
                foreground: colors.onPrimary,
              ),
              _AboutPill(
                'GPL-3.0',
                color: raised,
                foreground: colors.onSurfaceVariant,
              ),
            ],
          ),
          const SizedBox(height: 16),
          ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 420),
            child: Text(
              '连接 SMSATBOX 服务端，收发短信、查看来电和管理设备。',
              textAlign: TextAlign.center,
              style: AppTextStyle.subheadline
                  .of(context)
                  .copyWith(color: colors.onSurfaceVariant, height: 1.5),
            ),
          ),
          const SizedBox(height: 20),
          TonalButton(
            size: TonalButtonSize.bar,
            glyph: AppGlyphs.refresh,
            label: checkingUpdate ? '正在检查…' : '检查更新',
            onPressed: checkingUpdate ? null : onCheckUpdate,
          ),
          if (availableRelease case final release?) ...[
            const SizedBox(height: 8),
            Text(
              '可用更新 ${release.tag}',
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: colors.primary),
            ),
          ],
        ],
      ),
    );
  }
}

class _AboutPill extends StatelessWidget {
  const _AboutPill(this.label, {required this.color, required this.foreground});

  final String label;
  final Color color;
  final Color foreground;

  @override
  Widget build(BuildContext context) => DecoratedBox(
    decoration: ShapeDecoration(color: color, shape: AppShape.full),
    child: Padding(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
      child: Text(
        label,
        style: AppTextStyle.caption1
            .of(context, emphasized: true)
            .copyWith(color: foreground),
      ),
    ),
  );
}

class _AboutLink extends StatelessWidget {
  const _AboutLink({
    required this.glyph,
    required this.title,
    required this.label,
    required this.onPressed,
  });

  final Glyph glyph;
  final String title;
  final String label;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) => DecorationListItem(
    leading: _AboutBadge(glyph),
    title: Text(title),
    subtitle: Text(label, maxLines: 1, overflow: TextOverflow.ellipsis),
    trailing: const GlyphIcon(_externalGlyph, size: 20),
    onPressed: onPressed,
  );
}

class _AboutBadge extends StatelessWidget {
  const _AboutBadge(this.glyph);

  final Glyph glyph;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    return DecoratedBox(
      decoration: ShapeDecoration(
        color: context.raisedSurfaceLevel.colorOf(colors),
        shape: AppShape.md,
      ),
      child: SizedBox.square(
        dimension: 40,
        child: Center(
          child: GlyphIcon(glyph, size: 20, color: colors.onSurfaceVariant),
        ),
      ),
    );
  }
}
