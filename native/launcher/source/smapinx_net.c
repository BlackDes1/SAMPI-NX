// SMAPI-NX: socket() guard. Horizon has no AF_UNIX sockets; Ryujinx's bsd service throws (crashing the emulator)
// instead of returning an error, so reject them here. Linked with -Wl,--wrap=socket.
#include <errno.h>
#include <sys/socket.h>
#include "core.h"

int __real_socket(int domain, int type, int protocol);

int __wrap_socket(int domain, int type, int protocol)
{
    if (domain == AF_UNIX)
    {
        io_debugf("[smapinx] socket(AF_UNIX) rejected (not supported on Switch)");
        errno = EAFNOSUPPORT;
        return -1;
    }
    return __real_socket(domain, type, protocol);
}
