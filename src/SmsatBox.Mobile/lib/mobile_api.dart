import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/services.dart';

typedef Json = Map<String, dynamic>;

List<Json> rows(Object? value) =>
    (value as List?)?.whereType<Json>().toList() ?? const [];

String label(Object? value, [String fallback = '—']) =>
    value == null || value.toString().trim().isEmpty
    ? fallback
    : value.toString();

const appVersion = String.fromEnvironment(
  'SMSATBOX_VERSION',
  defaultValue: '4.2.0',
);
const mobilePlatform = MethodChannel('smsatbox/mobile');

enum ServerKind { center, lan }

class ApiError implements Exception {
  const ApiError(this.status, this.message);

  final int status;
  final String message;

  @override
  String toString() => message;
}

class MobileApi {
  MobileApi(String address, {this.token = '', this.kind = ServerKind.center})
    : endpoint = _baseUri(address);

  final Uri endpoint;
  final ServerKind kind;
  final HttpClient _http = HttpClient()
    ..connectionTimeout = const Duration(seconds: 8);
  String token;

  bool get isLan => kind == ServerKind.lan;
  Uri get root =>
      endpoint.replace(path: '${endpoint.path}${isLan ? '/api' : '/api/v1'}');

  static Uri _baseUri(String address) {
    var input = address.trim();
    if (!input.contains('://')) {
      final candidate = Uri.tryParse('http://$input');
      final host = candidate?.host ?? '';
      final local =
          host == 'localhost' ||
          host.endsWith('.local') ||
          InternetAddress.tryParse(host) != null;
      input = '${local ? 'http' : 'https'}://$input';
    }
    final uri = Uri.tryParse(input);
    if (uri == null ||
        !{'http', 'https'}.contains(uri.scheme) ||
        uri.host.isEmpty ||
        uri.userInfo.isNotEmpty ||
        uri.hasQuery ||
        uri.hasFragment) {
      throw const ApiError(0, '请输入有效的服务端地址');
    }
    final path = uri.path.replaceFirst(RegExp(r'/+$'), '');
    return uri.replace(path: path.replaceFirst(RegExp(r'/api(?:/v1)?$'), ''));
  }

  static Future<({ServerKind kind, String address})> detect(
    String address,
  ) async {
    final client = MobileApi(address);
    try {
      try {
        final health = await client._probe('/api/v1/health');
        if (health.data['ok'] == true && health.data['version'] is String) {
          return (kind: ServerKind.center, address: health.address);
        }
      } on ApiError catch (error) {
        if (error.status >= 500) rethrow;
      }
      try {
        final status = await client._probe('/api/status');
        if (status.data['device'] is String && status.data['online'] is bool ||
            status.data['error'] == 'unauthorized') {
          return (kind: ServerKind.lan, address: status.address);
        }
      } on ApiError catch (error) {
        if (error.status >= 500) rethrow;
      }
      throw const ApiError(0, '此地址没有返回可识别的 SMSATBOX 接口，请检查地址和端口');
    } finally {
      client.close();
    }
  }

  Future<({Json data, String address})> _probe(String path) async {
    var target = endpoint.replace(path: endpoint.path + path);
    for (var redirects = 0; redirects < 3; redirects++) {
      final response = await _exchange(
        'GET',
        target,
        null,
      ).timeout(const Duration(seconds: 8));
      if ({301, 302, 307, 308}.contains(response.status) &&
          response.location != null) {
        final next = target.resolve(response.location!);
        if (next.host != endpoint.host ||
            next.scheme != 'https' ||
            next.userInfo.isNotEmpty ||
            !next.path.endsWith(path)) {
          throw const ApiError(0, '服务端要求跳转，请输入最终的 HTTPS 地址');
        }
        target = next;
        continue;
      }
      final address = target
          .replace(
            path: target.path.substring(0, target.path.length - path.length),
          )
          .toString();
      if (response.status == 401 && response.data?['error'] == 'unauthorized') {
        return (data: response.data!, address: address);
      }
      return (data: _checked(response), address: address);
    }
    throw const ApiError(0, '服务端跳转次数过多，请输入最终地址');
  }

  Future<Json> get(String path, [Map<String, String>? query]) =>
      request('GET', path, query: query);

  Future<Json> request(
    String method,
    String path, {
    Json? body,
    Map<String, String>? query,
  }) async {
    final response = await _exchange(
      method,
      root.replace(path: root.path + path, queryParameters: query),
      body,
    ).timeout(const Duration(seconds: 20));
    return _checked(response);
  }

  Future<({int status, Json? data, String? location})> _exchange(
    String method,
    Uri target,
    Json? body,
  ) async {
    final request = await _http.openUrl(method, target);
    request.followRedirects = false;
    request.headers
      ..set(HttpHeaders.acceptHeader, 'application/json')
      ..set('X-Client-Version', appVersion)
      ..set('X-Client-Platform', 'android');
    if (token.isNotEmpty) {
      if (isLan) {
        request.headers.set('X-Token', token);
      } else {
        request.headers.set(HttpHeaders.authorizationHeader, 'Bearer $token');
      }
    }
    if (body != null) {
      final bytes = utf8.encode(jsonEncode(body));
      request.headers.contentType = ContentType.json;
      // The built-in 3.0 Web server reads Content-Length, not chunked bodies.
      request.contentLength = bytes.length;
      request.add(bytes);
    }
    final response = await request.close();
    final raw = await utf8.decoder.bind(response).join();
    Json? data;
    try {
      if (raw.isEmpty) {
        data = {};
      } else {
        final decoded = jsonDecode(raw);
        if (decoded is Json) data = decoded;
      }
    } on FormatException {
      // A proxy may send an HTML error page.
    }
    return (
      status: response.statusCode,
      data: data,
      location: response.headers.value(HttpHeaders.locationHeader),
    );
  }

  Json _checked(({int status, Json? data, String? location}) response) {
    final status = response.status;
    if (status >= 300 && status < 400) {
      throw ApiError(status, '服务端要求跳转，请检测地址或填写最终 HTTPS 地址');
    }
    if (status < 200 || status >= 300) {
      final detail = response.data?['detail'] ?? response.data?['error'];
      throw ApiError(status, detail is String ? detail : '服务端返回 $status');
    }
    return response.data ?? (throw const ApiError(0, '服务端返回了无法识别的数据'));
  }

  Future<String> signIn({
    String? username,
    required String secret,
    bool byToken = false,
  }) async {
    if (isLan) {
      final result = _checked(
        await _exchange(
          'POST',
          endpoint.replace(path: endpoint.path + '/login'),
          {'code': secret},
        ).timeout(const Duration(seconds: 20)),
      );
      token = label(result['token'], '');
      if (token.isEmpty) throw const ApiError(0, '局域网服务未返回会话令牌');
      return label((await get('/status'))['device'], '局域网设备');
    }
    if (byToken) token = secret;
    final response = byToken
        ? await get('/auth/verify')
        : await request(
            'POST',
            '/auth/login',
            body: {'username': username, 'password': secret},
          );
    if (!byToken) token = label(response['access_token'], '');
    if (token.isEmpty) throw const ApiError(0, '服务端未返回登录令牌');
    final user = response['user'] as Json?;
    return label(
      user?['display_name'],
      label(user?['username'], username ?? ''),
    );
  }

  Future<Json> messages({
    int offset = 0,
    String kind = '',
    int? slot,
    String keyword = '',
  }) async {
    const size = 50;
    if (!isLan) {
      return get('/messages', {
        'limit': '$size',
        'offset': '$offset',
        if (kind.isNotEmpty) 'kind': kind,
        if (slot != null) 'slot_id': '$slot',
        if (keyword.isNotEmpty) 'keyword': keyword,
      });
    }
    final data = await get('/messages', {'limit': '500'});
    final query = keyword.toLowerCase();
    final results = rows(data['items'])
        .where((item) => kind.isEmpty || item['kind'] == kind)
        .map(
          (item) => <String, dynamic>{
            ...item,
            'sender': label(item['contact'], label(item['number'], '未知号码')),
            'received_at': item['at'],
            'is_read': item['isRead'],
          },
        )
        .where(
          (item) =>
              query.isEmpty ||
              ['sender', 'number', 'content', 'code'].any(
                (key) => label(item[key], '').toLowerCase().contains(query),
              ),
        )
        .toList();
    return {
      'items': results.skip(offset).take(size).toList(),
      'total': results.length,
    };
  }

  Future<Json> statistics() => get(isLan ? '/status' : '/messages/stats');

  Future<List<Json>> devices() async {
    if (!isLan) return rows((await get('/devices'))['items']);
    final status = await get('/status');
    return [
      {
        'device_name': status['device'],
        'online': status['online'],
        'model': status['model'],
        'carrier': status['carrier'],
        'signal_dbm': status['signal'],
        'sim_state': status['simState'],
        'local_ip': endpoint.host,
        'last_seen_at': status['at'],
      },
    ];
  }

  Future<void> markRead(int id) async {
    if (id <= 0) throw const ApiError(0, '无效消息编号');
    if (isLan) {
      await request('POST', '/markread', query: {'id': '$id'});
    } else {
      await request('PATCH', '/messages/$id', body: {'is_read': true});
    }
  }

  Future<Json> markAllRead() =>
      request('POST', isLan ? '/markread' : '/messages/read-all');

  Future<void> sendSms(String number, String content, {int? slot}) async {
    await request(
      'POST',
      isLan ? '/send' : '/messages/send',
      body: {
        if (!isLan) 'slot_id': slot,
        (isLan ? 'number' : 'target_number'): number,
        'content': content,
      },
    );
  }

  Future<WebSocket> openEvents() => WebSocket.connect(
    root
        .replace(
          scheme: root.scheme == 'https' ? 'wss' : 'ws',
          path: '${root.path}/ws',
          queryParameters: {'token': token},
        )
        .toString(),
  ).timeout(const Duration(seconds: 12));

  void close() => _http.close(force: true);
}

String? parseEsimActivation(String? raw) {
  final value = raw?.trim() ?? '';
  final match = RegExp(
    r'^LPA:?\d*\$([^$]+)\$(.+)$',
    caseSensitive: false,
  ).firstMatch(value);
  if (match == null || match[1]!.trim().isEmpty || match[2]!.trim().isEmpty)
    return null;
  return value;
}

String friendlyError(Object error) => switch (error) {
  ApiError() => error.message,
  TimeoutException() => '连接超时，请重试',
  SocketException() => '无法连接服务端，请检查地址和网络',
  HandshakeException() => '无法建立 HTTPS 连接，请检查服务器证书',
  PlatformException() => error.message ?? '无法完成系统操作',
  _ => '操作失败，请重试',
};

String displayTime(Object? raw) {
  if (raw is! String || raw.isEmpty) return '—';
  final date = DateTime.tryParse(raw)?.toLocal();
  if (date == null) return raw;
  String pad(int n) => '$n'.padLeft(2, '0');
  return '${date.year}-${pad(date.month)}-${pad(date.day)}  ${pad(date.hour)}:${pad(date.minute)}';
}
