/* Stand-ins for libICE and libSM.
   Avalonia always opens an X session manager. libSM aborts with
   "free(): invalid pointer" when that open fails, which is normal on GNOME.
   Returning 0 from IceAddConnectionWatch skips that open. */
    .text
    .globl IceAddConnectionWatch
    .type IceAddConnectionWatch, @function
IceAddConnectionWatch:
    xor %eax, %eax
    ret
    .globl IceRemoveConnectionWatch
    .type IceRemoveConnectionWatch, @function
IceRemoveConnectionWatch:
    xor %eax, %eax
    ret
    .globl IceProcessMessages
    .type IceProcessMessages, @function
IceProcessMessages:
    xor %eax, %eax
    ret
    .globl IceSetErrorHandler
    .type IceSetErrorHandler, @function
IceSetErrorHandler:
    xor %eax, %eax
    ret
    .globl IceSetIOErrorHandler
    .type IceSetIOErrorHandler, @function
IceSetIOErrorHandler:
    xor %eax, %eax
    ret
    .globl SmcOpenConnection
    .type SmcOpenConnection, @function
SmcOpenConnection:
    xor %eax, %eax
    ret
    .globl SmcCloseConnection
    .type SmcCloseConnection, @function
SmcCloseConnection:
    ret
    .globl SmcSaveYourselfDone
    .type SmcSaveYourselfDone, @function
SmcSaveYourselfDone:
    ret
    .globl SmcInteractRequest
    .type SmcInteractRequest, @function
SmcInteractRequest:
    xor %eax, %eax
    ret
    .globl SmcInteractDone
    .type SmcInteractDone, @function
SmcInteractDone:
    ret
    .globl SmcGetIceConnection
    .type SmcGetIceConnection, @function
SmcGetIceConnection:
    xor %eax, %eax
    ret
    .globl SmcSetErrorHandler
    .type SmcSetErrorHandler, @function
SmcSetErrorHandler:
    xor %eax, %eax
    ret
    .section .note.GNU-stack, "", @progbits
