import 'dart:convert';
import 'dart:io';

const updateRepository = 'beibing173/smsatbox';
const projectUrl = 'https://github.com/$updateRepository';
const _releaseApi =
    'https://api.github.com/repos/$updateRepository/releases/latest';
const _checkTimeout = Duration(seconds: 10);
final _versionPattern = RegExp(
  r'^v?(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$',
);

class MobileRelease {
  MobileRelease(this.tag) : _version = _parseVersion(tag) {
    if (_version.group(4) != null) {
      throw FormatException('Expected a stable release', tag);
    }
  }

  final String tag;
  final RegExpMatch _version;

  String get releaseUrl =>
      '$projectUrl/releases/tag/${Uri.encodeComponent(tag)}';

  bool isNewerThan(String installed) {
    final current = _parseVersion(installed);
    for (var component = 1; component <= 3; component++) {
      final latestNumber = int.parse(_version.group(component)!);
      final currentNumber = int.parse(current.group(component)!);
      if (latestNumber != currentNumber) return latestNumber > currentNumber;
    }
    return current.group(4) != null;
  }
}

RegExpMatch _parseVersion(String value) =>
    _versionPattern.firstMatch(value) ??
    (throw FormatException('Unexpected version', value));

Future<MobileRelease> checkSmsatboxUpdate({Uri? endpoint}) async {
  final client = HttpClient()..connectionTimeout = _checkTimeout;
  try {
    return await _fetchLatest(
      client,
      endpoint ?? Uri.parse(_releaseApi),
    ).timeout(_checkTimeout);
  } finally {
    client.close(force: true);
  }
}

Future<MobileRelease> _fetchLatest(HttpClient client, Uri endpoint) async {
  final request = await client.getUrl(endpoint);
  request.headers
    ..set(HttpHeaders.acceptHeader, 'application/vnd.github+json')
    ..set(HttpHeaders.userAgentHeader, 'SMSATBOX-Android');
  final response = await request.close();
  if (response.statusCode != HttpStatus.ok) {
    throw HttpException('HTTP ${response.statusCode}', uri: endpoint);
  }
  final data = jsonDecode(await utf8.decoder.bind(response).join());
  if (data is Map<String, dynamic> &&
      data['prerelease'] == false &&
      data['draft'] == false &&
      data['tag_name'] is String) {
    return MobileRelease(data['tag_name'] as String);
  }
  throw const FormatException('Unexpected release response');
}
