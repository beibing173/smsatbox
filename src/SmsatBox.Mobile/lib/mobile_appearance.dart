part of 'main.dart';

enum _GlassMode {
  off(null, '关闭'),
  standard(LiquidGlassQuality.standard, '标准'),
  ultra(LiquidGlassQuality.ultra, '高质量');

  const _GlassMode(this.quality, this.label);

  final LiquidGlassQuality? quality;
  final String label;
}

const _palette = [
  ('雾紫', _seed),
  ('海蓝', Color(0xFF2563CD)),
  ('松绿', Color(0xFF177D68)),
  ('琥珀', Color(0xFFB06616)),
  ('珊瑚', Color(0xFFD05249)),
  ('玫红', Color(0xFFB53676)),
];

Color? _parseAccent(String text) {
  final hex = text.trim().replaceFirst('#', '');
  if (!RegExp(r'^[0-9a-fA-F]{6}$').hasMatch(hex)) return null;
  return Color(0xFF000000 | int.parse(hex, radix: 16));
}

String _hexAccent(Color value) =>
    '#${(value.toARGB32() & 0xFFFFFF).toRadixString(16).padLeft(6, '0').toUpperCase()}';

extension _MobileAppearance on _SmsatMobileState {
  Widget _appearancePage(BuildContext context, double bottom) => ListView(
    key: const PageStorageKey('appearance'),
    padding: context.listInsets.page(
      top: context.appBarInset,
      bottom: 16 + bottom,
    ),
    children: [
      ..._pageNotices(context, 4),
      _ThemePreview(glass: _glass.quality != null),
      const SizedBox(height: 14),
      SectionCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          spacing: 12,
          children: [
            heading('显示模式'),
            SegmentedControl<ThemeMode>(
              segments: const [
                (ThemeMode.system, '跟随系统'),
                (ThemeMode.light, '浅色'),
                (ThemeMode.dark, '深色'),
              ],
              value: _theme,
              onChanged: (mode) {
                _update(() => _theme = mode);
                unawaited(_savePreference({'theme_mode': mode.name}));
              },
            ),
            heading('液态玻璃'),
            SegmentedControl<_GlassMode>(
              segments: [
                for (final mode in _GlassMode.values) (mode, mode.label),
              ],
              value: _glass,
              onChanged: (mode) {
                _update(() => _glass = mode);
                unawaited(_savePreference({'glass_mode': mode.name}));
              },
            ),
            muted(context, '影响底部导航、分段控件和弹窗。高质量模式使用更细致的折射。'),
            heading('页面切换'),
            SegmentedControl<_PageMotion>(
              segments: const [
                (_PageMotion.fade, '淡化'),
                (_PageMotion.slide, '滑动'),
                (_PageMotion.off, '关闭动画'),
              ],
              value: _pageMotion,
              onChanged: (motion) {
                _update(() => _pageMotion = motion);
                unawaited(_savePreference({'page_motion': motion.name}));
              },
            ),
          ],
        ),
      ),
      const SizedBox(height: 12),
      SectionCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          spacing: 12,
          children: [
            heading('配色风格'),
            SegmentedControl<ColorStyle>(
              segments: const [
                (ColorStyle.vivid, '鲜明'),
                (ColorStyle.tinted, '染色'),
                (ColorStyle.soft, '柔和'),
                (ColorStyle.monochrome, '单色'),
              ],
              value: _colorStyle,
              onChanged: (style) {
                _update(() => _colorStyle = style);
                unawaited(_savePreference({'color_style': style.name}));
              },
            ),
            heading('强调色'),
            ListRow(
              padding: EdgeInsets.zero,
              title: const Text('跟随壁纸取色'),
              subtitle: _wallpaperAccent == null
                  ? const Text('需要 Android 12 或以上版本')
                  : null,
              trailing: Switch(
                value: _monet && _wallpaperAccent != null,
                onChanged: _wallpaperAccent == null
                    ? null
                    : (value) {
                        _update(() => _monet = value);
                        unawaited(_savePreference({'monet_enabled': value}));
                        if (value) unawaited(_refreshWallpaperAccent());
                      },
              ),
            ),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                for (final (name, color) in _palette)
                  _AccentSwatch(
                    name: name,
                    color: color,
                    selected:
                        (!_monet || _wallpaperAccent == null) &&
                        _customAccent == color,
                    onPressed: () => _applyAccent(color),
                  ),
              ],
            ),
            Align(
              alignment: Alignment.centerLeft,
              child: OutlinedButton(
                onPressed: () => _editAccent(context),
                child: Text('自定义 ${_hexAccent(_customAccent)}'),
              ),
            ),
          ],
        ),
      ),
    ],
  );

  void _applyAccent(Color color) {
    _update(() {
      _customAccent = color;
      _monet = false;
    });
    unawaited(
      _savePreference({
        'accent_hex': _hexAccent(color),
        'monet_enabled': false,
      }),
    );
  }

  Future<void> _editAccent(BuildContext context) async {
    final values = await editFields(context, '自定义强调色', [
      field('hex', '颜色值（#RRGGBB）', value: _hexAccent(_customAccent)),
    ], action: '应用');
    if (values == null || !mounted) return;
    final color = _parseAccent(values['hex'] ?? '');
    if (color == null) {
      _feedback('请输入 6 位十六进制颜色，例如 #6055B7', error: true);
      return;
    }
    _applyAccent(color);
  }
}

class _ThemePreview extends StatelessWidget {
  const _ThemePreview({required this.glass});

  final bool glass;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    const label = Padding(
      padding: EdgeInsets.symmetric(horizontal: 18, vertical: 12),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        spacing: 8,
        children: [
          GlyphIcon(AppGlyphs.inbox, size: 19),
          Text('主题预览', style: TextStyle(fontWeight: FontWeight.w700)),
        ],
      ),
    );

    return ClipRRect(
      borderRadius: BorderRadius.circular(22),
      child: SizedBox(
        height: 116,
        child: Stack(
          fit: StackFit.expand,
          children: [
            DecoratedBox(
              decoration: BoxDecoration(
                gradient: LinearGradient(
                  begin: Alignment.topLeft,
                  end: Alignment.bottomRight,
                  colors: [colors.primaryContainer, colors.tertiaryContainer],
                ),
              ),
            ),
            Positioned(
              left: -18,
              top: 25,
              width: 210,
              height: 34,
              child: DecoratedBox(
                decoration: ShapeDecoration(
                  color: colors.primary.withValues(alpha: .32),
                  shape: AppShape.full,
                ),
              ),
            ),
            Positioned(
              right: -24,
              bottom: 23,
              width: 210,
              height: 32,
              child: DecoratedBox(
                decoration: ShapeDecoration(
                  color: colors.tertiary.withValues(alpha: .40),
                  shape: AppShape.full,
                ),
              ),
            ),
            Center(
              child: glass
                  ? LiquidGlass(
                      style: LiquidGlassStyle.regular(colors),
                      child: label,
                    )
                  : Surface(
                      color: colors.surfaceContainerHigh,
                      shape: AppShape.full,
                      child: label,
                    ),
            ),
          ],
        ),
      ),
    );
  }
}

class _AccentSwatch extends StatelessWidget {
  const _AccentSwatch({
    required this.name,
    required this.color,
    required this.selected,
    required this.onPressed,
  });

  final String name;
  final Color color;
  final bool selected;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) => Semantics(
    label: name,
    selected: selected,
    button: true,
    child: Card(
      radius: 24,
      onPressed: onPressed,
      padding: EdgeInsets.zero,
      child: SizedBox.square(
        dimension: 46,
        child: Center(
          child: DecoratedBox(
            decoration: ShapeDecoration(color: color, shape: AppShape.full),
            child: SizedBox.square(
              dimension: 34,
              child: selected
                  ? GlyphIcon(
                      Glyphs.check,
                      size: 18,
                      color: const Color(0xFFFFFFFF),
                    )
                  : null,
            ),
          ),
        ),
      ),
    ),
  );
}
