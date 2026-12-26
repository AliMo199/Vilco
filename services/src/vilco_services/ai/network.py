"""
Connects only to addresses that the operator allows. People choose the address of their AI service themselves,
so without this check they could make Vilco call systems that only Vilco can reach.
"""

import ipaddress
import os
import socket
import ssl
from collections.abc import Iterable
from typing import Any

import httpcore
import httpx

LOOPBACK_NAMES = {"localhost", "127.0.0.1", "::1"}
TRANSLATED = ipaddress.ip_network("64:ff9b::/96")


def allows_private_addresses() -> bool:
    return os.environ.get("VILCO_AI_ALLOW_PRIVATE", "").strip().lower() == "true"


def is_allowed(address: str, allow_private: bool, encrypted: bool) -> bool:
    ip = ipaddress.ip_address(address.split("%")[0])
    if isinstance(ip, ipaddress.IPv6Address):
        if ip.ipv4_mapped is not None:
            ip = ip.ipv4_mapped
        elif ip.sixtofour is not None or ip.teredo is not None or ip in TRANSLATED:
            # These hide another address inside.
            return False
    if ip.is_loopback:
        return allow_private
    # Cloud servers hand out credentials at link-local addresses, so these are never allowed.
    if ip.is_link_local or ip.is_multicast or ip.is_unspecified or ip.is_reserved:
        return False
    # Keys and pictures cross the internet only with encryption.
    return encrypted if ip.is_global else allow_private


def resolve(host: str, port: int, allow_private: bool, encrypted: bool) -> list[str]:
    """Returns the addresses of a host. Fails unless all of them are allowed."""
    # Inside a container, "localhost" is the container. This names the computer around it.
    target = os.environ.get("VILCO_AI_LOCALHOST", "") if host in LOOPBACK_NAMES else ""
    try:
        found = socket.getaddrinfo(target or host, port, type=socket.SOCK_STREAM)
    except (OSError, UnicodeError) as error:
        raise httpcore.ConnectError("The name is unknown.") from error
    addresses = list(dict.fromkeys(str(entry[4][0]) for entry in found))
    if not all(is_allowed(address, allow_private, encrypted) for address in addresses):
        raise AddressNotAllowedError
    return addresses


class AddressNotAllowedError(httpcore.ConnectError):
    pass


class GuardedBackend(httpcore.NetworkBackend):
    """Checks the resolved address and connects to exactly that one, so a name cannot change in between."""

    def __init__(self, encrypted: bool) -> None:
        self._encrypted = encrypted
        self._backend = httpcore.SyncBackend()

    def connect_tcp(
        self,
        host: str,
        port: int,
        timeout: float | None = None,
        local_address: str | None = None,
        socket_options: Iterable[Any] | None = None,
    ) -> httpcore.NetworkStream:
        failure: Exception | None = None
        for address in resolve(host, port, allows_private_addresses(), self._encrypted):
            try:
                return self._backend.connect_tcp(address, port, timeout, local_address, socket_options)
            except (httpcore.ConnectError, httpcore.ConnectTimeout) as error:
                failure = error
        raise failure or httpcore.ConnectError("No connection.")

    def connect_unix_socket(self, *_: Any, **__: Any) -> httpcore.NetworkStream:
        raise httpcore.ConnectError("Sockets are not allowed.")


class GuardedTransport(httpx.HTTPTransport):
    def __init__(self, encrypted: bool = True) -> None:
        super().__init__(trust_env=False)
        self._pool = httpcore.ConnectionPool(
            ssl_context=ssl.create_default_context(),
            max_connections=4,
            network_backend=GuardedBackend(encrypted),
        )
