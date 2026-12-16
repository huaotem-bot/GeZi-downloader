# SPDX-License-Identifier: AGPL-3.0-or-later
"""Bounded, read-only Linux share adapter. See NOTICE for protocol references."""
from __future__ import annotations

import asyncio
import ipaddress
import json
import os
import re
import secrets
import stat
import time
from urllib.parse import parse_qs, urlsplit, urlunsplit

import aiohttp

HOSTS = {
    'pan.quark.cn': 'quark', 'drive.uc.cn': 'uc',
    'www.alipan.com': 'aliyun', 'www.aliyundrive.com': 'aliyun',
    'alipan.com': 'aliyun', 'aliyundrive.com': 'aliyun', 'pan.xunlei.com': 'xunlei',
    'pan.baidu.com': 'baidu',
}
BASES = {'quark': 'https://drive-pc.quark.cn', 'uc': 'https://pc-api.uc.cn',
         'aliyun': 'https://api.aliyundrive.com', 'xunlei': 'https://api-pan.xunlei.com'}
REFERERS = {'quark': 'https://pan.quark.cn/', 'uc': 'https://drive.uc.cn/',
            'aliyun': 'https://www.alipan.com/', 'xunlei': 'https://pan.xunlei.com/'}
BROWSER_UA = ('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 '
              '(KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36')
USER_AGENTS = {
    'quark': ('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 '
              '(KHTML, like Gecko) quark-cloud-drive/3.14.2 Chrome/112.0.5615.165 '
              'Electron/24.1.3.8 Safari/537.36 Channel/pckk_other_ch'),
    'uc': ('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 '
           '(KHTML, like Gecko) uc-cloud-drive/2.5.20 Chrome/100.0.4896.160 '
           'Electron/18.3.5.4-b478491100 Safari/537.36 Channel/ucpan_other_ch'),
}
MAX_PAGES = 20
MAX_ITEMS = 1000
MAX_BODY = 2 * 1024 * 1024


class ShareError(Exception):
    """Only fixed, non-secret categories may reach the model or stderr."""


def private_config(path: str) -> dict:
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
    try:
        info = os.fstat(fd)
        if (not stat.S_ISREG(info.st_mode) or info.st_mode & 0o077 or info.st_size > 65536
                or info.st_uid not in (0, os.geteuid())):
            raise ShareError('private_config_required')
        with os.fdopen(fd, encoding='utf-8', closefd=False) as stream:
            value = json.load(stream)
        if not isinstance(value, dict):
            raise ShareError('invalid_config')
        return value
    finally:
        os.close(fd)


def parse_share(text: str) -> dict:
    if not isinstance(text, str) or not 1 <= len(text) <= 6000:
        raise ShareError('invalid_share')
    # A separate URL is required: never interpret domains inside another URL's query.
    urls = re.findall(r'https?://[^\s<>"\'，。；、）】]+', text, re.I)
    if not urls:
        urls = re.findall(r'(?<![\w./@?=&-])(?:pan\.quark\.cn|drive\.uc\.cn|'
                          r'(?:www\.)?(?:alipan\.com|aliyundrive\.com)|'
                          r'pan\.xunlei\.com|pan\.baidu\.com)/s/[^\s<>，。；）】]+', text)
        urls = ['https://' + u for u in urls]
    if len(urls) != 1:
        raise ShareError('one_share_required')
    try:
        url = urlsplit(urls[0].rstrip('.,;)]}'))
        provider = HOSTS.get(url.hostname or '')
        if (not provider or url.username or url.password or url.port not in (None, 443)
                or url.scheme.lower() != 'https'):
            raise ShareError('invalid_share_host')
        match = re.fullmatch(r'/s/([A-Za-z0-9_-]{4,101})(?:/([A-Za-z0-9_-]{1,128}))?/?', url.path)
        if not match or (provider == 'baidu' and not match[1].startswith('1')):
            raise ShareError('invalid_share_path')
        codes = []
        for key, values in parse_qs(url.query).items():
            if key.lower() in {'pwd', 'password', 'passcode', 'code'}:
                codes.extend(values)
        outside_url = text.replace(urls[0], '')
        codes.extend(re.findall(r'(?:提取码|提取碼|密码|访问码|口令)\s*[:：=]?\s*'
                                r'([A-Za-z0-9]{1,16})(?![A-Za-z0-9])', outside_url))
        if any(not re.fullmatch(r'[A-Za-z0-9]{1,16}', c) for c in codes):
            raise ShareError('invalid_passcode')
        if len(set(codes)) > 1:
            raise ShareError('conflicting_passcodes')
        return {'provider': provider, 'id': match[1], 'parent': match[2] or '',
                'password': codes[0] if codes else ''}
    except ValueError:
        raise ShareError('invalid_share') from None


def https_link(value: object) -> str:
    if not isinstance(value, str) or len(value) > 16000 or any(ord(c) < 32 for c in value):
        raise ShareError('invalid_download_url')
    try:
        u = urlsplit(value)
        if u.scheme != 'https' or not u.hostname or u.username or u.password or u.port not in (None, 443):
            raise ShareError('invalid_download_url')
        if u.hostname == 'localhost' or '.' not in u.hostname:
            raise ShareError('invalid_download_url')
        try:
            if not ipaddress.ip_address(u.hostname).is_global:
                raise ShareError('invalid_download_url')
        except ValueError:
            pass
        return urlunsplit(u)
    except ValueError:
        raise ShareError('invalid_download_url') from None


class Adapter:
    def __init__(self, config: dict, request=None):
        self.config = config
        self.request_override = request
        self.cache = {}
        self.lock = asyncio.Lock()

    def account(self, provider):
        account = self.config.get('accounts', {}).get(provider, {})
        if not isinstance(account, dict):
            raise ShareError('invalid_account_config')
        return account

    async def request(self, provider, method, path, *, query=None, body=None, headers=None):
        # All operations are reads/token exchanges. Never retry cloud writes here.
        for attempt in range(3):
            try:
                return await self._request_once(provider, method, path, query=query,
                                                body=body, headers=headers)
            except ShareError as exc:
                if str(exc) != 'provider_temporarily_unavailable' or attempt == 2:
                    raise
                await asyncio.sleep(2 ** attempt)

    async def _request_once(self, provider, method, path, *, query=None, body=None, headers=None):
        if self.request_override:
            return await self.request_override(provider, method, path, query=query, body=body, headers=headers)
        account = self.account(provider)
        h = {'User-Agent': USER_AGENTS.get(provider, BROWSER_UA),
             'Referer': REFERERS.get(provider, ''),
             'Origin': REFERERS.get(provider, '').rstrip('/')}
        if provider in ('quark', 'uc') and account.get('cookie'):
            h['Cookie'] = account['cookie']
        if provider in ('aliyun', 'xunlei') and account.get('access_token'):
            h['Authorization'] = 'Bearer ' + account['access_token']
        if provider == 'xunlei' and account.get('captcha_token'):
            h['x-captcha-token'] = account['captcha_token']
        h.update(headers or {})
        base = BASES.get(provider)
        if provider == 'openlist':
            base = self.openlist_config().get('openlist_url', '').rstrip('/')
            parsed = urlsplit(base)
            if parsed.scheme not in ('http', 'https') or not parsed.hostname or parsed.username or parsed.password:
                raise ShareError('invalid_openlist_config')
        if not base:
            raise ShareError('unsupported_provider')
        try:
            async with aiohttp.ClientSession(timeout=aiohttp.ClientTimeout(total=25),
                                             cookie_jar=aiohttp.DummyCookieJar()) as session:
                async with session.request(method, base + path, params=query, json=body,
                                           headers=h, allow_redirects=False) as response:
                    if response.status in (401, 403):
                        raise ShareError('login_or_verification_required')
                    if response.status == 429 or response.status >= 500:
                        raise ShareError('provider_temporarily_unavailable')
                    if response.status != 200:
                        raise ShareError('provider_http_error')
                    raw = bytearray()
                    async for chunk in response.content.iter_chunked(65536):
                        raw.extend(chunk)
                        if len(raw) > MAX_BODY:
                            raise ShareError('response_too_large')
                    data = json.loads(raw)
            if not isinstance(data, dict):
                raise ShareError('invalid_provider_response')
            if data.get('error') or data.get('code') not in (None, 0, 200, '0', '200'):
                raise ShareError('provider_rejected_request')
            return data
        except (aiohttp.ClientError, asyncio.TimeoutError):
            raise ShareError('provider_temporarily_unavailable') from None
        except ValueError:
            raise ShareError('provider_unavailable') from None

    def openlist_config(self):
        # Reuse the existing operator-owned config, never copy its credentials into MCP config.
        path = self.config.get('openlist_config')
        if not path:
            raise ShareError('openlist_not_configured')
        return private_config(path)

    async def openlist_request(self, operation, path):
        config = self.openlist_config()
        login = await self.request('openlist', 'POST', '/api/auth/login', body={
            'username': config.get('openlist_user', ''), 'password': config.get('openlist_pass', '')})
        token = login.get('data', {}).get('token')
        if not token:
            raise ShareError('openlist_login_failed')
        return await self.request('openlist', 'POST', '/api/fs/' + operation,
                                  headers={'Authorization': token}, body={
                                      'path': path, 'password': '', 'page': 1,
                                      'per_page': MAX_ITEMS, 'refresh': False})

    @staticmethod
    def item(provider, item):
        if not isinstance(item, dict):
            raise ShareError('invalid_file_entry')
        if provider in ('quark', 'uc'):
            fid, name = item.get('fid'), item.get('file_name')
            directory = item.get('dir') is True or item.get('file_type') == 0
        elif provider == 'aliyun':
            fid, name = item.get('file_id'), item.get('name')
            directory = item.get('type') == 'folder'
        else:
            fid, name = item.get('id'), item.get('name')
            directory = item.get('kind') == 'drive#folder'
        if not isinstance(fid, str) or not fid or not isinstance(name, str):
            raise ShareError('invalid_file_entry')
        size = item.get('size')
        if isinstance(size, str) and size.isdigit():
            size = int(size)
        if size is not None and (type(size) is not int or size < 0):
            raise ShareError('invalid_file_size')
        return {'id': fid, 'name': name[:255], 'is_dir': directory, 'size': size,
                '_raw': {k: item[k] for k in ('share_fid_token', 'fid_token', 'web_content_link', 'link') if k in item}}

    def remember(self, share, items, token=''):
        now = time.monotonic()
        self.cache = {k: v for k, v in self.cache.items() if v['expires'] > now}
        if len(self.cache) >= 32:
            raise ShareError('too_many_active_shares')
        ref = secrets.token_urlsafe(24)
        self.cache[ref] = {'share': share, 'items': items, 'token': token, 'expires': now + 600}
        return self.listing_page(ref, 1)

    def listing_page(self, reference, page=1):
        record = self.cache.get(reference)
        if record is None or record['expires'] <= time.monotonic():
            raise ShareError('reference_expired_relist_original_share')
        items = record['items']
        pages = max(1, (len(items) + 9) // 10)
        if type(page) is not int or not 1 <= page <= pages:
            raise ShareError('invalid_page')
        return {'reference': reference, 'provider': record['share']['provider'],
                'complete': True, 'page': page, 'pages': pages, 'total': len(items),
                'has_more': page < pages,
                'items': [{k: v for k, v in i.items() if k != '_raw'}
                          for i in items[(page - 1) * 10:page * 10]]}

    async def list_share(self, text):
        share = parse_share(text)
        if share['provider'] == 'baidu':
            return {'provider': 'baidu', 'status': 'use_existing_baidu_workflow',
                    'message': '百度分享仍使用现有网盘下载入口；这里不重复转存或发送'}
        return await self.list_directory(share)

    async def list_directory(self, share):
        provider, ident = share['provider'], share['id']
        token, cursor, seen, items = '', '', set(), []
        query = {'pr': 'ucpro' if provider == 'quark' else 'UCBrowser', 'fr': 'pc'}
        if provider in ('quark', 'uc'):
            data = await self.request(provider, 'POST', '/1/clouddrive/share/sharepage/token',
                                      query=query, body={'pwd_id': ident, 'passcode': share['password']})
            token = data.get('data', {}).get('stoken')
        elif provider == 'aliyun':
            data = await self.request(provider, 'POST', '/v2/share_link/get_share_token',
                                      body={'share_id': ident, 'share_pwd': share['password']})
            token = data.get('share_token')
        else:
            account = self.account(provider)
            if not account.get('device_id'):
                raise ShareError('xunlei_device_login_required')
            # Root validation supplies the token needed by every child directory.
            data = await self.request(provider, 'GET', '/drive/v1/share', query={
                'share_id': ident, 'pass_code': share['password'], 'limit': 1,
                'device_id': account['device_id'], 'client_id': 'Xqp0kJBXWhwaTpB6'})
            if data.get('share_status', '').startswith('PASS_CODE_'):
                raise ShareError('passcode_required_or_invalid')
            token = data.get('pass_code_token', '')
        if provider != 'xunlei' and (not isinstance(token, str) or not token):
            raise ShareError('share_token_missing')
        for page in range(1, MAX_PAGES + 1):
            if provider in ('quark', 'uc'):
                params = {**query, 'pwd_id': ident, 'stoken': token,
                          'pdir_fid': share['parent'] or '0', '_page': page, '_size': 50,
                          '_fetch_total': 1, '_fetch_banner': 0, '_fetch_share': 0,
                          'force': 0, 'ver': 2, 'fetch_share_full_path': 0,
                          '_sort': 'file_type:asc,updated_at:desc'}
                data = await self.request(provider, 'GET' if provider == 'quark' else 'POST',
                    '/1/clouddrive/share/sharepage/' + ('detail' if provider == 'quark' else 'v2/detail'),
                    query=params, body=params if provider == 'uc' else None)
                detail = data.get('data', {})
                metadata = data.get('metadata', {})
                if provider == 'uc':
                    detail = detail.get('detail_info', {})
                    metadata = metadata.get('detail_meta', {})
                batch = detail.get('list')
                total = metadata.get('_total')
                more = isinstance(batch, list) and len(batch) == 50
                if type(total) is int:
                    more = len(items) + len(batch or []) < total
            elif provider == 'aliyun':
                data = await self.request(provider, 'POST', '/adrive/v2/file/list_by_share',
                    headers={'x-share-token': token}, body={'share_id': ident,
                        'parent_file_id': share['parent'] or 'root', 'limit': 50, 'marker': cursor,
                        'order_by': 'name', 'order_direction': 'ASC'})
                batch, next_cursor = data.get('items'), data.get('next_marker', '')
                more = bool(next_cursor)
            else:
                root = not share['parent']
                params = {'share_id': ident, 'limit': 50, 'page_token': cursor,
                          'device_id': self.account(provider)['device_id'],
                          'client_id': 'Xqp0kJBXWhwaTpB6'}
                params.update({'pass_code': share['password']} if root else {
                    'parent_id': share['parent'], 'pass_code_token': token})
                data = await self.request(provider, 'GET', '/drive/v1/share' + ('' if root else '/detail'),
                                          query=params)
                if data.get('share_status', '').startswith('PASS_CODE_'):
                    raise ShareError('passcode_required_or_invalid')
                batch, next_cursor = data.get('files'), data.get('next_page_token', '')
                more = bool(next_cursor)
            if not isinstance(batch, list) or any(not isinstance(i, dict) for i in batch):
                raise ShareError('file_list_missing')
            normalized = [self.item(provider, i) for i in batch]
            if more and (not normalized or all(i['id'] in seen for i in normalized)):
                raise ShareError('pagination_stalled')
            for item in normalized:
                if item['id'] not in seen:
                    items.append(item)
                    seen.add(item['id'])
            if len(items) > MAX_ITEMS:
                raise ShareError('listing_limit_exceeded')
            if not more:
                return self.remember(share, items, token)
            if provider in ('aliyun', 'xunlei'):
                if next_cursor == cursor:
                    raise ShareError('pagination_stalled')
                cursor = next_cursor
        raise ShareError('listing_limit_exceeded')

    def selected(self, reference, file_id):
        record = self.cache.get(reference)
        if record is None or record['expires'] <= time.monotonic():
            self.cache.pop(reference, None)
            raise ShareError('reference_expired_relist_original_share')
        matches = [i for i in record['items'] if i['id'] == file_id]
        if len(matches) != 1:
            raise ShareError('file_not_in_listing')
        return record, matches[0]

    async def browse(self, reference, file_id):
        record, item = self.selected(reference, file_id)
        if not item['is_dir']:
            raise ShareError('not_a_directory')
        if record['share']['provider'] == 'openlist':
            return await self.list_openlist(record['share']['mount'], item['_raw']['path'])
        return await self.list_directory({**record['share'], 'parent': file_id})

    async def link(self, reference, file_id):
        record, item = self.selected(reference, file_id)
        if item['is_dir']:
            raise ShareError('select_a_file')
        share, token = record['share'], record['token']
        provider, raw = share['provider'], item['_raw']
        url = None
        if provider in ('quark', 'uc'):
            if not self.account(provider).get('cookie'):
                raise ShareError('login_required')
            data = await self.request(provider, 'POST', '/1/clouddrive/file/download',
                query={'pr': 'ucpro' if provider == 'quark' else 'UCBrowser', 'fr': 'pc', 'entry': 'ft',
                       'sys': 'win32', 've': '3.14.2' if provider == 'quark' else '1.8.8'},
                body={'fids': [file_id], 'fids_token': [raw.get('share_fid_token') or raw.get('fid_token', '')],
                      'pwd_id': share['id'], 'stoken': token})
            entries = data.get('data')
            if isinstance(entries, dict):
                entries = entries.get('list') or entries.get('files') or [entries]
            if isinstance(entries, list):
                matches = [e for e in entries if isinstance(e, dict) and (e.get('fid') or e.get('file_id')) == file_id]
                if len(matches) == 1:
                    url = matches[0].get('download_url') or matches[0].get('url')
        elif provider == 'aliyun':
            if not self.account(provider).get('access_token'):
                raise ShareError('login_required')
            data = await self.request(provider, 'POST', '/v2/file/get_share_link_download_url',
                headers={'x-share-token': token}, body={
                    'share_id': share['id'], 'file_id': file_id, 'expire_sec': 600})
            url = data.get('download_url') or data.get('url')
        elif provider == 'xunlei':
            url = raw.get('web_content_link') or (raw.get('link') or {}).get('url')
        elif provider == 'openlist':
            data = await self.openlist_request('get', raw['absolute_path'])
            entry = data.get('data', {})
            if entry.get('name') != item['name'] or entry.get('is_dir'):
                raise ShareError('file_changed_relist')
            url = entry.get('raw_url')
        if not url:
            raise ShareError('direct_link_unavailable_no_transfer_performed')
        return {'name': item['name'], 'url': https_link(url),
                'temporary': True, 'downloaded': False,
                'note': '临时链接，可能需要原账号客户端；未转存、未下载或发送文件'}

    async def list_openlist(self, mount, path='/'):
        config = self.openlist_config()
        # Only operator-selected mount roots; never expose the OpenList admin root.
        mounts = self.config.get('openlist_mounts', {})
        if not isinstance(mounts, dict) or mount not in mounts:
            raise ShareError('mount_not_allowed')
        base = mounts[mount]
        if base == '$baidu':
            base = config.get('openlist_pan_path')
        if (not isinstance(base, str) or not base.startswith('/') or base == '/'
                or '..' in base.split('/') or '\\' in base):
            raise ShareError('invalid_mount')
        if (not isinstance(path, str) or len(path) > 1024 or '\\' in path
                or '..' in path.split('/') or any(ord(c) < 32 for c in path)):
            raise ShareError('invalid_path')
        relative = '/' + '/'.join(p for p in path.split('/') if p and p != '.')
        absolute = base.rstrip('/') + (relative if relative != '/' else '')
        data = (await self.openlist_request('list', absolute)).get('data', {})
        content = data.get('content')
        if not isinstance(content, list):
            raise ShareError('file_list_missing')
        if data.get('total', len(content)) > len(content) or len(content) > MAX_ITEMS:
            raise ShareError('listing_limit_exceeded')
        items = []
        for index, entry in enumerate(content):
            name = entry.get('name')
            if not isinstance(name, str) or name in ('', '.', '..') or '/' in name or '\\' in name:
                raise ShareError('invalid_file_entry')
            child = relative.rstrip('/') + '/' + name
            items.append({'id': str(index + 1), 'name': name, 'is_dir': entry.get('is_dir') is True,
                          'size': entry.get('size'), '_raw': {
                              'path': child, 'absolute_path': base.rstrip('/') + child}})
        return self.remember({'provider': 'openlist', 'mount': mount}, items)
