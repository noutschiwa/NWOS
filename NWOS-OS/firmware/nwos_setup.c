/*
 * NWOS Firmware Setup (UEFI) - pre-boot setup and boot manager prototype.
 *
 * This is a freestanding x86_64 UEFI application. It runs before the OS,
 * shows a BIOS-style setup screen, stores settings in a UEFI NVRAM variable,
 * chainloads the NWOS boot loader and can reboot into the mainboard firmware
 * setup. It is NOT a replacement for the motherboard firmware (BIOS/UEFI).
 */

typedef unsigned long long UINT64;
typedef unsigned int UINT32;
typedef unsigned short UINT16;
typedef unsigned char UINT8;
typedef UINT64 UINTN;
typedef long long INT64;
typedef int INT32;
typedef short INT16;
typedef signed char INT8;
typedef UINT16 CHAR16;
typedef UINT8 BOOLEAN;
typedef void VOID;
typedef UINTN EFI_STATUS;
typedef UINT64 EFI_PHYSICAL_ADDRESS;
typedef UINT64 EFI_VIRTUAL_ADDRESS;
typedef VOID *EFI_HANDLE;
typedef VOID *EFI_EVENT;

#if defined(_MSC_VER)
#define EFIAPI
#else
#define EFIAPI __attribute__((ms_abi))
#endif

#define EFI_SUCCESS 0ULL
#define EFI_ERROR(Status) (((INT64)(Status)) < 0)
#define EFI_BUFFER_TOO_SMALL 0x8000000000000005ULL
#define EFI_NOT_READY 0x8000000000000006ULL
#define EFI_NOT_FOUND 0x800000000000000eULL
#define EFI_LOAD_ERROR 0x8000000000000001ULL
#define EFI_SECURITY_VIOLATION 0x8000000000000026ULL

#define EFI_BLACK 0x00
#define EFI_BLUE 0x01
#define EFI_GREEN 0x02
#define EFI_CYAN 0x03
#define EFI_RED 0x04
#define EFI_LIGHTGRAY 0x07
#define EFI_DARKGRAY 0x08
#define EFI_LIGHTBLUE 0x09
#define EFI_LIGHTGREEN 0x0A
#define EFI_LIGHTCYAN 0x0B
#define EFI_LIGHTRED 0x0C
#define EFI_YELLOW 0x0E
#define EFI_WHITE 0x0F

#define EFI_ATTR_NORMAL (EFI_LIGHTGRAY | (EFI_BLACK << 4))
#define EFI_ATTR_HEADER (EFI_LIGHTCYAN | (EFI_BLUE << 4))
#define EFI_ATTR_SELECTED (EFI_WHITE | (EFI_BLUE << 4))
#define EFI_ATTR_ACCENT (EFI_YELLOW | (EFI_BLACK << 4))
#define EFI_ATTR_OK (EFI_LIGHTGREEN | (EFI_BLACK << 4))
#define EFI_ATTR_ERROR (EFI_LIGHTRED | (EFI_BLACK << 4))
#define EFI_ATTR_DIM (EFI_LIGHTGRAY | (EFI_BLACK << 4))

#define EFI_VARIABLE_NON_VOLATILE 0x00000001u
#define EFI_VARIABLE_BOOTSERVICE_ACCESS 0x00000002u
#define EFI_VARIABLE_RUNTIME_ACCESS 0x00000004u
#define NWOS_VARIABLE_ATTRIBUTES \
    (EFI_VARIABLE_NON_VOLATILE | EFI_VARIABLE_BOOTSERVICE_ACCESS | EFI_VARIABLE_RUNTIME_ACCESS)

#define EFI_FILE_MODE_READ 0x0000000000000001ULL

#define EFI_LOCATE_BY_PROTOCOL 2

#define NWOS_SETTINGS_SIGNATURE 0x4E574F53u
#define NWOS_SETTINGS_VERSION 1u

typedef struct {
    UINT64 Signature;
    UINT32 Revision;
    UINT32 HeaderSize;
    UINT32 CRC32;
    UINT32 Reserved;
} EFI_TABLE_HEADER;

typedef struct {
    UINT16 Year;
    UINT8 Month;
    UINT8 Day;
    UINT8 Hour;
    UINT8 Minute;
    UINT8 Second;
    UINT8 Pad1;
    UINT32 Nanosecond;
    INT16 TimeZone;
    UINT8 Daylight;
    UINT8 Pad2;
} EFI_TIME;

typedef struct {
    UINT32 Data1;
    UINT16 Data2;
    UINT16 Data3;
    UINT8 Data4[8];
} EFI_GUID;

typedef struct {
    UINT8 Type;
    UINT8 SubType;
    UINT16 Length;
} EFI_DEVICE_PATH_PROTOCOL;

typedef struct {
    UINT16 ScanCode;
    CHAR16 UnicodeChar;
} EFI_INPUT_KEY;

typedef struct _EFI_SIMPLE_TEXT_INPUT_PROTOCOL EFI_SIMPLE_TEXT_INPUT_PROTOCOL;
struct _EFI_SIMPLE_TEXT_INPUT_PROTOCOL {
    EFI_STATUS (EFIAPI *Reset)(EFI_SIMPLE_TEXT_INPUT_PROTOCOL *This, BOOLEAN ExtendedVerification);
    EFI_STATUS (EFIAPI *ReadKeyStroke)(EFI_SIMPLE_TEXT_INPUT_PROTOCOL *This, EFI_INPUT_KEY *Key);
    EFI_EVENT WaitForKey;
};

typedef struct {
    INT32 MaxMode;
    INT32 Mode;
    INT32 Attribute;
    INT32 CursorColumn;
    INT32 CursorRow;
    BOOLEAN CursorVisible;
} EFI_SIMPLE_TEXT_OUTPUT_MODE;

typedef struct _EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL;
struct _EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL {
    EFI_STATUS (EFIAPI *Reset)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, BOOLEAN ExtendedVerification);
    EFI_STATUS (EFIAPI *OutputString)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, CHAR16 *String);
    EFI_STATUS (EFIAPI *TestString)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, CHAR16 *String);
    EFI_STATUS (EFIAPI *QueryMode)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, UINTN ModeNumber, UINTN *Columns, UINTN *Rows);
    EFI_STATUS (EFIAPI *SetMode)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, UINTN ModeNumber);
    EFI_STATUS (EFIAPI *SetAttribute)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, UINTN Attribute);
    EFI_STATUS (EFIAPI *ClearScreen)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This);
    EFI_STATUS (EFIAPI *SetCursorPosition)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, UINTN Column, UINTN Row);
    EFI_STATUS (EFIAPI *EnableCursor)(EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *This, BOOLEAN Visible);
    EFI_SIMPLE_TEXT_OUTPUT_MODE *Mode;
};

typedef struct {
    UINT32 Type;
    UINT32 Pad;
    EFI_PHYSICAL_ADDRESS PhysicalStart;
    EFI_VIRTUAL_ADDRESS VirtualStart;
    UINT64 NumberOfPages;
    UINT64 Attribute;
} EFI_MEMORY_DESCRIPTOR;

typedef enum {
    AllocateAnyPages,
    AllocateMaxAddress,
    AllocateAddress,
    MaxAllocateType
} EFI_ALLOCATE_TYPE;

typedef enum {
    EfiReservedMemoryType,
    EfiLoaderCode,
    EfiLoaderData,
    EfiBootServicesCode,
    EfiBootServicesData,
    EfiRuntimeServicesCode,
    EfiRuntimeServicesData,
    EfiConventionalMemory,
    EfiUnusableMemory,
    EfiACPIReclaimMemory,
    EfiACPIMemoryNVS,
    EfiMemoryMappedIO,
    EfiMemoryMappedIOPortSpace,
    EfiPalCode,
    EfiPersistentMemory,
    EfiMaxMemoryType
} EFI_MEMORY_TYPE;

typedef enum {
    EfiResetCold,
    EfiResetWarm,
    EfiResetShutdown,
    EfiResetPlatformSpecific
} EFI_RESET_TYPE;

typedef struct _EFI_BOOT_SERVICES EFI_BOOT_SERVICES;
struct _EFI_BOOT_SERVICES {
    EFI_TABLE_HEADER Hdr;
    VOID (EFIAPI *RaiseTPL)(UINTN NewTpl);
    VOID (EFIAPI *RestoreTPL)(UINTN OldTpl);
    EFI_STATUS (EFIAPI *AllocatePages)(EFI_ALLOCATE_TYPE Type, EFI_MEMORY_TYPE MemoryType, UINTN Pages, EFI_PHYSICAL_ADDRESS *Memory);
    EFI_STATUS (EFIAPI *FreePages)(EFI_PHYSICAL_ADDRESS Memory, UINTN Pages);
    EFI_STATUS (EFIAPI *GetMemoryMap)(UINTN *MemoryMapSize, EFI_MEMORY_DESCRIPTOR *MemoryMap, UINTN *MapKey, UINTN *DescriptorSize, UINT32 *DescriptorVersion);
    EFI_STATUS (EFIAPI *AllocatePool)(EFI_MEMORY_TYPE PoolType, UINTN Size, VOID **Buffer);
    EFI_STATUS (EFIAPI *FreePool)(VOID *Buffer);
    EFI_STATUS (EFIAPI *CreateEvent)(UINT32 Type, UINTN NotifyTpl, VOID *NotifyFunction, VOID *NotifyContext, EFI_EVENT *Event);
    EFI_STATUS (EFIAPI *SetTimer)(EFI_EVENT Event, UINTN Type, UINT64 TriggerTime);
    EFI_STATUS (EFIAPI *WaitForEvent)(UINTN NumberOfEvents, EFI_EVENT *Event, UINTN *Index);
    EFI_STATUS (EFIAPI *SignalEvent)(EFI_EVENT Event);
    EFI_STATUS (EFIAPI *CloseEvent)(EFI_EVENT Event);
    EFI_STATUS (EFIAPI *CheckEvent)(EFI_EVENT Event);
    EFI_STATUS (EFIAPI *InstallProtocolInterface)(EFI_HANDLE *Handle, EFI_GUID *Protocol, UINTN InterfaceType, VOID *Interface);
    EFI_STATUS (EFIAPI *ReinstallProtocolInterface)(EFI_HANDLE Handle, EFI_GUID *Protocol, VOID *OldInterface, VOID *NewInterface);
    EFI_STATUS (EFIAPI *UninstallProtocolInterface)(EFI_HANDLE Handle, EFI_GUID *Protocol, VOID *Interface);
    EFI_STATUS (EFIAPI *HandleProtocol)(EFI_HANDLE Handle, EFI_GUID *Protocol, VOID **Interface);
    VOID *Reserved;
    EFI_STATUS (EFIAPI *RegisterProtocolNotify)(EFI_GUID *Protocol, EFI_EVENT Event, VOID **Registration);
    EFI_STATUS (EFIAPI *LocateHandle)(UINTN SearchType, EFI_GUID *Protocol, VOID *SearchKey, UINTN *BufferSize, EFI_HANDLE *Buffer);
    EFI_STATUS (EFIAPI *LocateDevicePath)(EFI_GUID *Protocol, EFI_DEVICE_PATH_PROTOCOL **DevicePath, EFI_HANDLE *Device);
    EFI_STATUS (EFIAPI *InstallConfigurationTable)(EFI_GUID *Guid, VOID *Table);
    EFI_STATUS (EFIAPI *LoadImage)(BOOLEAN BootPolicy, EFI_HANDLE ParentImageHandle, EFI_DEVICE_PATH_PROTOCOL *DevicePath, VOID *SourceBuffer, UINTN SourceSize, EFI_HANDLE *ImageHandle);
    EFI_STATUS (EFIAPI *StartImage)(EFI_HANDLE ImageHandle, UINTN *ExitDataSize, CHAR16 **ExitData);
    EFI_STATUS (EFIAPI *Exit)(EFI_HANDLE ImageHandle, EFI_STATUS ExitStatus, UINTN ExitDataSize, CHAR16 *ExitData);
    EFI_STATUS (EFIAPI *UnloadImage)(EFI_HANDLE ImageHandle);
    EFI_STATUS (EFIAPI *ExitBootServices)(EFI_HANDLE ImageHandle, UINTN MapKey);
    UINT64 (EFIAPI *GetNextMonotonicCount)(VOID);
    EFI_STATUS (EFIAPI *Stall)(UINTN Microseconds);
    EFI_STATUS (EFIAPI *SetWatchdogTimer)(UINTN Timeout, UINT64 WatchdogCode, UINTN DataSize, CHAR16 *WatchdogData);
    EFI_STATUS (EFIAPI *ConnectController)(EFI_HANDLE ControllerHandle, EFI_HANDLE *DriverImageHandle, EFI_DEVICE_PATH_PROTOCOL *RemainingDevicePath, BOOLEAN Recursive);
    EFI_STATUS (EFIAPI *DisconnectController)(EFI_HANDLE ControllerHandle, EFI_HANDLE DriverImageHandle, EFI_HANDLE ChildHandle);
    EFI_STATUS (EFIAPI *OpenProtocol)(EFI_HANDLE Handle, EFI_GUID *Protocol, VOID **Interface, EFI_HANDLE AgentHandle, EFI_HANDLE ControllerHandle, UINT32 Attributes);
    EFI_STATUS (EFIAPI *CloseProtocol)(EFI_HANDLE Handle, EFI_GUID *Protocol, EFI_HANDLE AgentHandle, EFI_HANDLE ControllerHandle);
    EFI_STATUS (EFIAPI *OpenProtocolInformation)(EFI_HANDLE Handle, EFI_GUID *Protocol, VOID **EntryBuffer, UINTN *EntryCount);
    EFI_STATUS (EFIAPI *ProtocolsPerHandle)(EFI_HANDLE Handle, EFI_GUID ***ProtocolBuffer, UINTN *ProtocolBufferCount);
    EFI_STATUS (EFIAPI *LocateHandleBuffer)(UINTN SearchType, EFI_GUID *Protocol, VOID *SearchKey, UINTN *NoHandles, EFI_HANDLE **Buffer);
    EFI_STATUS (EFIAPI *LocateProtocol)(EFI_GUID *Protocol, VOID *Registration, VOID **Interface);
};

typedef struct _EFI_RUNTIME_SERVICES EFI_RUNTIME_SERVICES;
struct _EFI_RUNTIME_SERVICES {
    EFI_TABLE_HEADER Hdr;
    EFI_STATUS (EFIAPI *GetTime)(EFI_TIME *Time, VOID *Capabilities);
    EFI_STATUS (EFIAPI *SetTime)(EFI_TIME *Time);
    EFI_STATUS (EFIAPI *GetWakeupTime)(BOOLEAN *Enabled, BOOLEAN *Pending, EFI_TIME *Time);
    EFI_STATUS (EFIAPI *SetWakeupTime)(BOOLEAN Enable, EFI_TIME *Time);
    EFI_STATUS (EFIAPI *SetVirtualAddressMap)(UINTN MemoryMapSize, UINTN DescriptorSize, UINT32 DescriptorVersion, VOID *VirtualMap);
    EFI_STATUS (EFIAPI *ConvertPointer)(UINTN DebugDisposition, VOID **Address);
    EFI_STATUS (EFIAPI *GetVariable)(CHAR16 *VariableName, EFI_GUID *VendorGuid, UINT32 *Attributes, UINTN *DataSize, VOID *Data);
    EFI_STATUS (EFIAPI *GetNextVariableName)(UINTN *VariableNameSize, CHAR16 *VariableName, EFI_GUID *VendorGuid);
    EFI_STATUS (EFIAPI *SetVariable)(CHAR16 *VariableName, EFI_GUID *VendorGuid, UINT32 Attributes, UINTN DataSize, VOID *Data);
    EFI_STATUS (EFIAPI *GetNextHighMonotonicCount)(UINT32 *HighCount);
    VOID (EFIAPI *ResetSystem)(EFI_RESET_TYPE ResetType, EFI_STATUS ResetStatus, UINTN DataSize, VOID *ResetData);
};

typedef struct {
    EFI_GUID VendorGuid;
    VOID *VendorTable;
} EFI_CONFIGURATION_TABLE;

typedef struct {
    EFI_TABLE_HEADER Hdr;
    CHAR16 *FirmwareVendor;
    UINT32 FirmwareRevision;
    EFI_HANDLE ConsoleInHandle;
    EFI_SIMPLE_TEXT_INPUT_PROTOCOL *ConIn;
    EFI_HANDLE ConsoleOutHandle;
    EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *ConOut;
    EFI_HANDLE StandardErrorHandle;
    EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *StdErr;
    EFI_RUNTIME_SERVICES *RuntimeServices;
    EFI_BOOT_SERVICES *BootServices;
    UINTN NumberOfTableEntries;
    EFI_CONFIGURATION_TABLE *ConfigurationTable;
} EFI_SYSTEM_TABLE;

typedef struct {
    UINT32 Revision;
    EFI_HANDLE ParentHandle;
    EFI_SYSTEM_TABLE *SystemTable;
    EFI_HANDLE DeviceHandle;
    EFI_DEVICE_PATH_PROTOCOL *FilePath;
    VOID *Reserved;
    UINT32 LoadOptionsSize;
    VOID *LoadOptions;
    VOID *ImageBase;
    UINT64 ImageSize;
    UINT32 ImageCodeType;
    UINT32 ImageDataType;
    EFI_STATUS (EFIAPI *Unload)(EFI_HANDLE ImageHandle);
} EFI_LOADED_IMAGE_PROTOCOL;

typedef struct _EFI_FILE_PROTOCOL EFI_FILE_PROTOCOL;
struct _EFI_FILE_PROTOCOL {
    UINT64 Revision;
    EFI_STATUS (EFIAPI *Open)(EFI_FILE_PROTOCOL *This, EFI_FILE_PROTOCOL **NewHandle, CHAR16 *FileName, UINT64 OpenMode, UINT64 Attributes);
    EFI_STATUS (EFIAPI *Close)(EFI_FILE_PROTOCOL *This);
    EFI_STATUS (EFIAPI *Delete)(EFI_FILE_PROTOCOL *This);
    EFI_STATUS (EFIAPI *Read)(EFI_FILE_PROTOCOL *This, UINTN *BufferSize, VOID *Buffer);
    EFI_STATUS (EFIAPI *Write)(EFI_FILE_PROTOCOL *This, UINTN *BufferSize, VOID *Buffer);
    EFI_STATUS (EFIAPI *GetPosition)(EFI_FILE_PROTOCOL *This, UINT64 *Position);
    EFI_STATUS (EFIAPI *SetPosition)(EFI_FILE_PROTOCOL *This, UINT64 Position);
    EFI_STATUS (EFIAPI *GetInfo)(EFI_FILE_PROTOCOL *This, EFI_GUID *InformationType, UINTN *BufferSize, VOID *Buffer);
    EFI_STATUS (EFIAPI *SetInfo)(EFI_FILE_PROTOCOL *This, EFI_GUID *InformationType, UINTN BufferSize, VOID *Buffer);
    EFI_STATUS (EFIAPI *Flush)(EFI_FILE_PROTOCOL *This);
};

typedef struct _EFI_SIMPLE_FILE_SYSTEM_PROTOCOL EFI_SIMPLE_FILE_SYSTEM_PROTOCOL;
struct _EFI_SIMPLE_FILE_SYSTEM_PROTOCOL {
    UINT64 Revision;
    EFI_STATUS (EFIAPI *OpenVolume)(EFI_SIMPLE_FILE_SYSTEM_PROTOCOL *This, EFI_FILE_PROTOCOL **Root);
};

typedef struct {
    UINT64 Size;
    UINT64 FileSize;
    UINT64 PhysicalSize;
    EFI_TIME CreateTime;
    EFI_TIME LastAccessTime;
    EFI_TIME ModificationTime;
    UINT64 Attribute;
    CHAR16 FileName[1];
} EFI_FILE_INFO;

static EFI_GUID g_loaded_image_guid = {
    0x5B1B31A1u, 0x9562u, 0x11d2u, {0x8E, 0x3F, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B}
};
static EFI_GUID g_simple_file_system_guid = {
    0x964e5b22u, 0x6459u, 0x11d2u, {0x8e, 0x39, 0x00, 0xa0, 0xc9, 0x69, 0x72, 0x3b}
};
static EFI_GUID g_file_info_guid = {
    0x09576e92u, 0x6d3fu, 0x11d2u, {0x8e, 0x39, 0x00, 0xa0, 0xc9, 0x69, 0x72, 0x3b}
};
static EFI_GUID g_global_variable_guid = {
    0x8be4df61u, 0x93cau, 0x11d2u, {0xaa, 0x0d, 0x00, 0xe0, 0x98, 0x03, 0x2b, 0x8c}
};
static EFI_GUID g_nwos_setup_guid = {
    0x4e574f53u, 0x5345u, 0x5455u, {0x89, 0x50, 0x20, 0x26, 0x12, 0x31, 0x00, 0x01}
};

typedef struct {
    UINT32 Signature;
    UINT32 Version;
    UINT32 AutoBoot;
    UINT32 BootDelay;
    UINT32 BootFile;
} NWOS_SETTINGS;

static EFI_SYSTEM_TABLE *g_st;
static EFI_BOOT_SERVICES *g_bs;
static EFI_RUNTIME_SERVICES *g_rt;
static EFI_HANDLE g_image_handle;
static NWOS_SETTINGS g_settings;
static CHAR16 g_own_path[260];
static int g_serial_available;
static int g_memory_ready;
static UINT64 g_memory_total_bytes;
static UINTN g_memory_regions;
static int g_secure_boot; /* -1 unknown, 0 off, 1 on */
static UINTN g_selected;

static CHAR16 *const BOOT_CANDIDATES[] = {
    u"\\EFI\\NWOS\\grubx64.efi",
    u"\\EFI\\NWOS\\bootx64.efi",
    u"\\EFI\\BOOT\\BOOTX64.EFI",
    u"\\EFI\\BOOT\\grubx64.efi"
};
static const CHAR16 *const BOOT_LABELS[] = {
    u"Automatisch",
    u"\\EFI\\NWOS\\grubx64.efi",
    u"\\EFI\\NWOS\\bootx64.efi",
    u"\\EFI\\BOOT\\BOOTX64.EFI",
    u"\\EFI\\BOOT\\grubx64.efi"
};
#define BOOT_CANDIDATE_COUNT (sizeof(BOOT_CANDIDATES) / sizeof(BOOT_CANDIDATES[0]))

/* ---------- Small freestanding memory/string helpers ---------- */

void *memset(void *destination, int value, UINTN size)
{
    UINT8 *bytes = (UINT8 *)destination;
    UINTN index;
    for (index = 0; index < size; index++) {
        bytes[index] = (UINT8)value;
    }
    return destination;
}

void *memcpy(void *destination, const void *source, UINTN size)
{
    UINT8 *to = (UINT8 *)destination;
    const UINT8 *from = (const UINT8 *)source;
    UINTN index;
    for (index = 0; index < size; index++) {
        to[index] = from[index];
    }
    return destination;
}

void *memmove(void *destination, const void *source, UINTN size)
{
    UINT8 *to = (UINT8 *)destination;
    const UINT8 *from = (const UINT8 *)source;
    if (to == from || size == 0) {
        return destination;
    }
    if (to < from) {
        UINTN index;
        for (index = 0; index < size; index++) {
            to[index] = from[index];
        }
    } else {
        UINTN index = size;
        while (index > 0) {
            index--;
            to[index] = from[index];
        }
    }
    return destination;
}

static UINTN wstrlen(const CHAR16 *text)
{
    UINTN length = 0;
    while (text[length] != 0) {
        length++;
    }
    return length;
}

static int is_device_path_end(const UINT8 *node)
{
    return node[0] == 0x7F && node[1] == 0xFF;
}

static CHAR16 to_lower_ascii(CHAR16 character)
{
    if (character >= 'A' && character <= 'Z') {
        return (CHAR16)(character + ('a' - 'A'));
    }
    return character;
}

static int paths_equal(const CHAR16 *left, const CHAR16 *right)
{
    UINTN li = 0;
    UINTN ri = 0;
    while (left[li] == '\\' || left[li] == '/') {
        li++;
    }
    while (right[ri] == '\\' || right[ri] == '/') {
        ri++;
    }
    for (;;) {
        CHAR16 lc = left[li];
        CHAR16 rc = right[ri];
        if (lc == '/' || lc == '\\') {
            lc = '\\';
        }
        if (rc == '/' || rc == '\\') {
            rc = '\\';
        }
        if (to_lower_ascii(lc) != to_lower_ascii(rc)) {
            return 0;
        }
        if (lc == 0) {
            return 1;
        }
        li++;
        ri++;
    }
}

static void copy_text(CHAR16 *destination, UINTN capacity, const CHAR16 *source)
{
    UINTN index = 0;
    if (capacity == 0) {
        return;
    }
    while (index + 1 < capacity && source[index] != 0) {
        destination[index] = source[index];
        index++;
    }
    destination[index] = 0;
}

/* ---------- COM1 debug output (optional, ignored if no UART responds) ---------- */

static void serial_out(UINT16 port, UINT8 value)
{
#if defined(__x86_64__) || defined(_M_X64)
    __asm__ volatile("outb %0, %1" : : "a"(value), "Nd"(port));
#else
    (void)port;
    (void)value;
#endif
}

static UINT8 serial_in(UINT16 port)
{
#if defined(__x86_64__) || defined(_M_X64)
    UINT8 value;
    __asm__ volatile("inb %1, %0" : "=a"(value) : "Nd"(port));
    return value;
#else
    (void)port;
    return 0xFF;
#endif
}

static void serial_init(void)
{
    serial_out(0x3F8 + 1, 0x00);
    serial_out(0x3F8 + 3, 0x80);
    serial_out(0x3F8 + 0, 0x01);
    serial_out(0x3F8 + 1, 0x00);
    serial_out(0x3F8 + 3, 0x03);
    serial_out(0x3F8 + 2, 0xC7);
    serial_out(0x3F8 + 4, 0x0B);
    g_serial_available = serial_in(0x3F8 + 5) != 0xFF;
}

static void serial_write_char(char character)
{
    UINTN attempt = 0;
    while ((serial_in(0x3F8 + 5) & 0x20) == 0 && attempt < 100000) {
        attempt++;
    }
    if (attempt < 100000) {
        serial_out(0x3F8, (UINT8)character);
    }
}

static void serial_write(const char *text)
{
    if (!g_serial_available) {
        return;
    }
    while (*text != 0) {
        serial_write_char(*text);
        text++;
    }
}

static void serial_write_wide(const CHAR16 *text)
{
    if (!g_serial_available) {
        return;
    }
    while (*text != 0) {
        serial_write_char(*text < 128 ? (char)*text : '?');
        text++;
    }
}

/* ---------- Console helpers ---------- */

static void set_color(UINTN attribute)
{
    g_st->ConOut->SetAttribute(g_st->ConOut, attribute);
}

static void print(const CHAR16 *text)
{
    g_st->ConOut->OutputString(g_st->ConOut, (CHAR16 *)text);
}

static void print_dec(UINT64 value)
{
    CHAR16 buffer[24];
    UINTN index = 0;
    if (value == 0) {
        print(u"0");
        return;
    }
    while (value > 0 && index < 23) {
        buffer[index++] = (CHAR16)('0' + (value % 10));
        value /= 10;
    }
    while (index > 0) {
        CHAR16 single[2];
        single[0] = buffer[--index];
        single[1] = 0;
        print(single);
    }
}

static void clear_screen(void)
{
    g_st->ConOut->SetAttribute(g_st->ConOut, EFI_ATTR_NORMAL);
    g_st->ConOut->ClearScreen(g_st->ConOut);
    g_st->ConOut->SetCursorPosition(g_st->ConOut, 0, 0);
    g_st->ConOut->EnableCursor(g_st->ConOut, 0);
}

static void print_line(const CHAR16 *text)
{
    print(text);
    print(u"\r\n");
}

static EFI_STATUS read_key_nonblocking(EFI_INPUT_KEY *key)
{
    if (g_st->ConIn == 0) {
        return EFI_NOT_READY;
    }
    return g_st->ConIn->ReadKeyStroke(g_st->ConIn, key);
}

static EFI_STATUS read_key_blocking(EFI_INPUT_KEY *key)
{
    EFI_STATUS status;
    UINTN index = 0;
    if (g_st->ConIn == 0) {
        return EFI_NOT_READY;
    }
    if (g_st->ConIn->WaitForKey != 0) {
        g_bs->WaitForEvent(1, &g_st->ConIn->WaitForKey, &index);
    }
    status = g_st->ConIn->ReadKeyStroke(g_st->ConIn, key);
    return status;
}

static void wait_for_enter(void)
{
    EFI_INPUT_KEY key;
    set_color(EFI_ATTR_ACCENT);
    print_line(u"\r\nTaste druecken, um zum Menue zurueckzukehren ...");
    for (;;) {
        if (read_key_blocking(&key) == EFI_SUCCESS) {
            if (key.UnicodeChar == '\r' || key.ScanCode == 0x17) {
                return;
            }
        }
    }
}

/* ---------- Settings in UEFI NVRAM ---------- */

static void settings_defaults(void)
{
    g_settings.Signature = NWOS_SETTINGS_SIGNATURE;
    g_settings.Version = NWOS_SETTINGS_VERSION;
    g_settings.AutoBoot = 1;
    g_settings.BootDelay = 3;
    g_settings.BootFile = 0;
}

static int valid_delay(UINT32 delay)
{
    return delay == 0 || delay == 1 || delay == 3 || delay == 5 || delay == 10;
}

static void settings_load(void)
{
    NWOS_SETTINGS loaded;
    UINTN size = sizeof(loaded);
    UINT32 attributes = 0;
    EFI_STATUS status;

    settings_defaults();
    memset(&loaded, 0, sizeof(loaded));
    status = g_rt->GetVariable(u"NwosSetup", &g_nwos_setup_guid, &attributes, &size, &loaded);
    if (EFI_ERROR(status) || size < sizeof(loaded) || loaded.Signature != NWOS_SETTINGS_SIGNATURE ||
        loaded.Version != NWOS_SETTINGS_VERSION) {
        return;
    }
    if (loaded.AutoBoot > 1 || !valid_delay(loaded.BootDelay) || loaded.BootFile > BOOT_CANDIDATE_COUNT) {
        return;
    }
    g_settings = loaded;
}

static EFI_STATUS settings_save(void)
{
    g_settings.Signature = NWOS_SETTINGS_SIGNATURE;
    g_settings.Version = NWOS_SETTINGS_VERSION;
    return g_rt->SetVariable(
        u"NwosSetup",
        &g_nwos_setup_guid,
        NWOS_VARIABLE_ATTRIBUTES,
        sizeof(g_settings),
        &g_settings
    );
}

static void settings_delete(void)
{
    g_rt->SetVariable(u"NwosSetup", &g_nwos_setup_guid, 0, 0, 0);
}

/* ---------- Firmware information ---------- */

static void collect_firmware_info(void)
{
    UINTN map_size = 0;
    UINTN map_key = 0;
    UINTN descriptor_size = 0;
    UINT32 descriptor_version = 0;
    EFI_STATUS status;
    UINT8 *buffer;
    UINTN offset;

    g_memory_ready = 0;
    g_memory_total_bytes = 0;
    g_memory_regions = 0;
    g_secure_boot = -1;

    {
        UINT8 value = 0;
        UINTN size = sizeof(value);
        UINT32 attributes = 0;
        if (g_rt->GetVariable(u"SecureBoot", &g_global_variable_guid, &attributes, &size, &value) == EFI_SUCCESS && size >= 1) {
            g_secure_boot = value ? 1 : 0;
        }
    }

    status = g_bs->GetMemoryMap(&map_size, 0, &map_key, &descriptor_size, &descriptor_version);
    if (status != EFI_BUFFER_TOO_SMALL || descriptor_size == 0) {
        return;
    }
    map_size += descriptor_size * 4;
    buffer = 0;
    if (EFI_ERROR(g_bs->AllocatePool(EfiLoaderData, map_size, (VOID **)&buffer)) || buffer == 0) {
        return;
    }
    status = g_bs->GetMemoryMap(&map_size, (EFI_MEMORY_DESCRIPTOR *)buffer, &map_key, &descriptor_size, &descriptor_version);
    if (!EFI_ERROR(status) && descriptor_size >= sizeof(EFI_MEMORY_DESCRIPTOR)) {
        for (offset = 0; offset + descriptor_size <= map_size; offset += descriptor_size) {
            EFI_MEMORY_DESCRIPTOR *descriptor = (EFI_MEMORY_DESCRIPTOR *)(buffer + offset);
            g_memory_regions++;
            if (descriptor->Type != EfiMemoryMappedIO && descriptor->Type != EfiMemoryMappedIOPortSpace) {
                g_memory_total_bytes += descriptor->NumberOfPages * 4096ULL;
            }
        }
        g_memory_ready = 1;
    }
    g_bs->FreePool(buffer);
}

/* ---------- File system and image loading ---------- */

static void extract_own_path(EFI_LOADED_IMAGE_PROTOCOL *loaded)
{
    const UINT8 *node;
    g_own_path[0] = 0;
    if (loaded == 0 || loaded->FilePath == 0) {
        return;
    }
    node = (const UINT8 *)loaded->FilePath;
    for (;;) {
        UINT8 type = node[0];
        UINT8 subtype = node[1];
        UINT16 length = (UINT16)(node[2] | ((UINT16)node[3] << 8));
        if (is_device_path_end(node) || length < 4) {
            break;
        }
        if (type == 4 && subtype == 4 && length >= 6) {
            const CHAR16 *name = (const CHAR16 *)(node + 4);
            UINTN capacity = (UINTN)((length - 4) / 2);
            UINTN index = 0;
            while (index + 1 < sizeof(g_own_path) / sizeof(g_own_path[0]) && index < capacity && name[index] != 0) {
                g_own_path[index] = name[index];
                index++;
            }
            g_own_path[index] = 0;
            return;
        }
        node += length;
    }
}

static EFI_STATUS load_and_start_image(EFI_HANDLE device_handle, const CHAR16 *path)
{
    EFI_SIMPLE_FILE_SYSTEM_PROTOCOL *file_system = 0;
    EFI_FILE_PROTOCOL *root = 0;
    EFI_FILE_PROTOCOL *file = 0;
    EFI_FILE_INFO *info = 0;
    VOID *buffer = 0;
    EFI_HANDLE child = 0;
    EFI_STATUS status;
    UINTN info_size = 0;
    UINTN read_size = 0;
    UINTN image_size = 0;

    if (device_handle == 0) {
        return EFI_NOT_FOUND;
    }
    status = g_bs->HandleProtocol(device_handle, &g_simple_file_system_guid, (VOID **)&file_system);
    if (EFI_ERROR(status) || file_system == 0) {
        return EFI_NOT_FOUND;
    }
    status = file_system->OpenVolume(file_system, &root);
    if (EFI_ERROR(status) || root == 0) {
        return status;
    }
    status = root->Open(root, &file, (CHAR16 *)path, EFI_FILE_MODE_READ, 0);
    if (EFI_ERROR(status) || file == 0) {
        root->Close(root);
        return EFI_NOT_FOUND;
    }

    status = file->GetInfo(file, &g_file_info_guid, &info_size, 0);
    if (status != EFI_BUFFER_TOO_SMALL || info_size < sizeof(EFI_FILE_INFO)) {
        file->Close(file);
        root->Close(root);
        return EFI_LOAD_ERROR;
    }
    status = g_bs->AllocatePool(EfiLoaderData, info_size, (VOID **)&info);
    if (EFI_ERROR(status) || info == 0) {
        file->Close(file);
        root->Close(root);
        return EFI_LOAD_ERROR;
    }
    status = file->GetInfo(file, &g_file_info_guid, &info_size, info);
    if (EFI_ERROR(status) || info->FileSize == 0 || info->FileSize > (64ULL * 1024ULL * 1024ULL)) {
        g_bs->FreePool(info);
        file->Close(file);
        root->Close(root);
        return EFI_LOAD_ERROR;
    }
    image_size = (UINTN)info->FileSize;
    g_bs->FreePool(info);

    status = g_bs->AllocatePool(EfiLoaderData, image_size, &buffer);
    if (EFI_ERROR(status) || buffer == 0) {
        file->Close(file);
        root->Close(root);
        return EFI_LOAD_ERROR;
    }
    read_size = image_size;
    status = file->Read(file, &read_size, buffer);
    if (EFI_ERROR(status) || read_size == 0) {
        g_bs->FreePool(buffer);
        file->Close(file);
        root->Close(root);
        return EFI_LOAD_ERROR;
    }
    image_size = read_size;

    serial_write("NWOS setup: LoadImage ");
    serial_write_wide(path);
    serial_write("\n");
    /* SourceBuffer is supplied, so LoadImage does not need a device path. */
    status = g_bs->LoadImage(0, g_image_handle, 0, buffer, image_size, &child);
    file->Close(file);
    root->Close(root);
    g_bs->FreePool(buffer);
    if (EFI_ERROR(status)) {
        return status;
    }
    serial_write("NWOS setup: StartImage\n");
    status = g_bs->StartImage(child, 0, 0);
    if (child != 0) {
        g_bs->UnloadImage(child);
    }
    return status;
}

/* ---------- Boot / power actions ---------- */

static int boot_entry_allowed(UINTN candidate_index)
{
    if (g_settings.BootFile == 0) {
        return 1;
    }
    return candidate_index == (UINTN)(g_settings.BootFile - 1);
}

static EFI_STATUS boot_nwos(void)
{
    EFI_LOADED_IMAGE_PROTOCOL *loaded = 0;
    EFI_HANDLE own_device = 0;
    EFI_HANDLE *handles = 0;
    UINTN handle_count = 0;
    EFI_STATUS last_error = EFI_NOT_FOUND;
    UINTN handle_index;
    UINTN candidate_index;
    int started_any = 0;

    if (!EFI_ERROR(g_bs->HandleProtocol(g_image_handle, &g_loaded_image_guid, (VOID **)&loaded)) && loaded != 0) {
        own_device = loaded->DeviceHandle;
    }

    if (own_device != 0) {
        for (candidate_index = 0; candidate_index < BOOT_CANDIDATE_COUNT; candidate_index++) {
            EFI_STATUS status;
            if (!boot_entry_allowed(candidate_index)) {
                continue;
            }
            if (g_own_path[0] != 0 && paths_equal(g_own_path, BOOT_CANDIDATES[candidate_index])) {
                continue;
            }
            status = load_and_start_image(own_device, BOOT_CANDIDATES[candidate_index]);
            if (!EFI_ERROR(status)) {
                return EFI_SUCCESS;
            }
            if (status != EFI_NOT_FOUND) {
                last_error = status;
            }
        }
    }

    if (EFI_ERROR(g_bs->LocateHandleBuffer(
            EFI_LOCATE_BY_PROTOCOL,
            &g_simple_file_system_guid,
            0,
            &handle_count,
            &handles
        ))) {
        return last_error;
    }
    for (handle_index = 0; handle_index < handle_count; handle_index++) {
        if (handles[handle_index] == own_device) {
            continue;
        }
        for (candidate_index = 0; candidate_index < BOOT_CANDIDATE_COUNT; candidate_index++) {
            EFI_STATUS status;
            if (!boot_entry_allowed(candidate_index)) {
                continue;
            }
            if (g_own_path[0] != 0 && paths_equal(g_own_path, BOOT_CANDIDATES[candidate_index])) {
                continue;
            }
            started_any = 1;
            status = load_and_start_image(handles[handle_index], BOOT_CANDIDATES[candidate_index]);
            if (!EFI_ERROR(status)) {
                g_bs->FreePool(handles);
                return EFI_SUCCESS;
            }
            if (status != EFI_NOT_FOUND) {
                last_error = status;
            }
        }
    }
    g_bs->FreePool(handles);
    if (!started_any && last_error == EFI_NOT_FOUND) {
        return EFI_NOT_FOUND;
    }
    return last_error;
}

static EFI_STATUS open_firmware_setup(void)
{
    UINT64 indications = 0;
    UINTN size = sizeof(indications);
    UINT32 attributes = 0;
    EFI_STATUS status;

    g_rt->GetVariable(u"OsIndications", &g_global_variable_guid, &attributes, &size, &indications);
    indications |= 0x0000000000000001ULL; /* EFI_OS_INDICATIONS_BOOT_TO_FW_UI */
    status = g_rt->SetVariable(
        u"OsIndications",
        &g_global_variable_guid,
        NWOS_VARIABLE_ATTRIBUTES,
        sizeof(indications),
        &indications
    );
    if (EFI_ERROR(status)) {
        return status;
    }
    g_rt->ResetSystem(EfiResetWarm, EFI_SUCCESS, 0, 0);
    return EFI_SUCCESS;
}

/* ---------- Menu UI ---------- */

static UINTN menu_item_count(void)
{
    return 9;
}

static void display_value_for_item(UINTN index, CHAR16 *buffer, UINTN capacity)
{
    if (index == 1) {
        print_dec(g_settings.BootDelay);
        print(u" s");
        return;
    }
    if (index == 2) {
        print(g_settings.AutoBoot ? u"Ja" : u"Nein");
        return;
    }
    if (index == 3) {
        copy_text(buffer, capacity, BOOT_LABELS[g_settings.BootFile]);
        return;
    }
}

static void draw_menu(const CHAR16 *status_message, UINTN status_attribute)
{
    static const CHAR16 *const items[] = {
        u"NWOS starten",
        u"Startverzoegerung",
        u"Auto-Start",
        u"Boot-Datei",
        u"Einstellungen speichern",
        u"Einstellungen zuruecksetzen",
        u"Mainboard-UEFI oeffnen",
        u"Neu starten",
        u"Herunterfahren"
    };
    UINTN index;
    UINT64 ram_mib = g_memory_total_bytes / (1024ULL * 1024ULL);
    UINTN firmware_major = (UINTN)(g_st->Hdr.Revision >> 16);
    UINTN firmware_minor = (UINTN)(g_st->Hdr.Revision & 0xFFFF);

    clear_screen();
    set_color(EFI_ATTR_HEADER);
    for (index = 0; index < 78; index++) {
        print(u" ");
    }
    print(u"\r\n");
    print(u"  NWOS FIRMWARE SETUP (UEFI) 0.1");
    for (index = 0; index < 42; index++) {
        print(u" ");
    }
    print(u"\r\n");
    for (index = 0; index < 78; index++) {
        print(u" ");
    }
    print(u"\r\n");
    set_color(EFI_ATTR_NORMAL);
    print(u"  Firmware: ");
    print(g_st->FirmwareVendor != 0 ? g_st->FirmwareVendor : u"Unbekannt");
    print(u"  |  UEFI ");
    print_dec(firmware_major);
    print(u".");
    print_dec(firmware_minor);
    print(u"\r\n  Secure Boot: ");
    if (g_secure_boot < 0) {
        print(u"Unbekannt");
    } else {
        print(g_secure_boot ? u"An" : u"Aus");
    }
    print(u"  |  RAM: ");
    if (g_memory_ready) {
        print_dec(ram_mib);
        print(u" MiB");
    } else {
        print(u"Unbekannt");
    }
    print(u"  |  Speicherbereiche: ");
    print_dec(g_memory_regions);
    print(u"\r\n  Kernel: Linux (Debian)  |  NWOS-Systemkern: Cardinal  |  NWOS VPT4 1.4.1.1\r\n");
    set_color(EFI_ATTR_DIM);
    print_line(u"  ----------------------------------------------------------------------------");
    set_color(EFI_ATTR_NORMAL);

    for (index = 0; index < menu_item_count(); index++) {
        int selected = index == g_selected;
        set_color(selected ? EFI_ATTR_SELECTED : EFI_ATTR_NORMAL);
        print(selected ? u"  > " : u"    ");
        print(items[index]);
        if (index >= 1 && index <= 3) {
            UINTN pad = wstrlen(items[index]);
            UINTN spaces = pad < 24 ? 24 - pad : 2;
            UINTN space_index;
            for (space_index = 0; space_index < spaces; space_index++) {
                print(u" ");
            }
            print(u": ");
            if (index == 3) {
                CHAR16 value[96];
                value[0] = 0;
                display_value_for_item(index, value, sizeof(value) / sizeof(value[0]));
                print(value);
            } else {
                display_value_for_item(index, 0, 0);
            }
        }
        print(u"\r\n");
    }

    set_color(EFI_ATTR_DIM);
    print_line(u"  ----------------------------------------------------------------------------");
    set_color(EFI_ATTR_NORMAL);
    print_line(u"  Pfeiltasten: auswaehlen  |  Enter: bestaetigen  |  Esc: NWOS starten");
    print_line(u"  Aendern: Enter oder Links/Rechts. Einstellungen liegen im UEFI-NVRAM.");
    print(u"\r\n  ");
    if (status_message != 0 && status_message[0] != 0) {
        set_color(status_attribute);
        print(status_message);
    } else {
        set_color(EFI_ATTR_DIM);
        print(u"Bereit.");
    }
    set_color(EFI_ATTR_NORMAL);
    print_line(u"");
}

static int change_setting(UINTN index)
{
    if (index == 1) {
        static const UINT32 delays[] = {0, 1, 3, 5, 10};
        UINTN i;
        UINTN current = 0;
        for (i = 0; i < sizeof(delays) / sizeof(delays[0]); i++) {
            if (delays[i] == g_settings.BootDelay) {
                current = i;
            }
        }
        g_settings.BootDelay = delays[(current + 1) % (sizeof(delays) / sizeof(delays[0]))];
    } else if (index == 2) {
        g_settings.AutoBoot = g_settings.AutoBoot ? 0 : 1;
    } else if (index == 3) {
        g_settings.BootFile = (g_settings.BootFile + 1) % (UINT32)(BOOT_CANDIDATE_COUNT + 1);
    } else {
        return 0;
    }
    return 1;
}

static UINTN select_next_menu_item(UINTN selected, int direction)
{
    UINTN count = menu_item_count();
    if (direction > 0) {
        return selected + 1 >= count ? 0 : selected + 1;
    }
    return selected == 0 ? count - 1 : selected - 1;
}

static void show_status_and_wait(const CHAR16 *title, const CHAR16 *detail, UINTN attribute)
{
    clear_screen();
    set_color(attribute);
    print_line(u"\r\n  NWOS FIRMWARE SETUP");
    print_line(u"  ============================================================");
    print_line(u"");
    print(u"  ");
    print_line(title);
    if (detail != 0) {
        print(u"  ");
        print_line(detail);
    }
    set_color(EFI_ATTR_NORMAL);
    wait_for_enter();
}

static void handle_selected_item(void)
{
    switch (g_selected) {
    case 0: {
        EFI_STATUS status;
        draw_menu(u"Starte NWOS ...", EFI_ATTR_OK);
        serial_write("NWOS setup: boot NWOS\n");
        status = boot_nwos();
        if (EFI_ERROR(status)) {
            CHAR16 message[128];
            UINTN index = 0;
            const CHAR16 *prefix = u"Boot-Loader nicht gefunden oder Start fehlgeschlagen (";
            copy_text(message, sizeof(message) / sizeof(message[0]), prefix);
            index = wstrlen(message);
            {
                static const CHAR16 digits[] = u"0123456789ABCDEF";
                int shift;
                for (shift = 0; shift < 16 && index + 1 < sizeof(message) / sizeof(message[0]); shift++) {
                    message[index++] = digits[(status >> (60 - shift * 4)) & 0xF];
                }
            }
            message[index++] = ')';
            message[index] = 0;
            show_status_and_wait(
                u"NWOS konnte nicht gestartet werden.",
                message,
                EFI_ATTR_ERROR
            );
        }
        break;
    }
    case 1:
    case 2:
    case 3:
        change_setting(g_selected);
        draw_menu(u"Geaendert (noch nicht gespeichert).", EFI_ATTR_ACCENT);
        break;
    case 4: {
        EFI_STATUS status = settings_save();
        if (EFI_ERROR(status)) {
            show_status_and_wait(
                u"Speichern im UEFI-NVRAM fehlgeschlagen.",
                u"Das Mainboard/Secure Boot erlaubt diese Variable nicht.",
                EFI_ATTR_ERROR
            );
        } else {
            draw_menu(u"Einstellungen im UEFI-NVRAM gespeichert.", EFI_ATTR_OK);
        }
        break;
    }
    case 5:
        settings_delete();
        settings_defaults();
        draw_menu(u"Einstellungen zurueckgesetzt und NVRAM-Eintrag geloescht.", EFI_ATTR_OK);
        break;
    case 6: {
        EFI_STATUS status = open_firmware_setup();
        show_status_and_wait(
            u"Mainboard-UEFI konnte nicht geoeffnet werden.",
            status == EFI_SUCCESS ? u"Neustart wurde angefordert." : u"OsIndications wird von dieser Firmware nicht unterstuetzt.",
            EFI_ATTR_ERROR
        );
        break;
    }
    case 7:
        g_rt->ResetSystem(EfiResetCold, EFI_SUCCESS, 0, 0);
        break;
    case 8:
        g_rt->ResetSystem(EfiResetShutdown, EFI_SUCCESS, 0, 0);
        break;
    default:
        break;
    }
}

static void run_setup(void)
{
    EFI_INPUT_KEY key;

    collect_firmware_info();
    settings_load();
    g_selected = 0;
    draw_menu(u"Bereit. Auto-Start ist aktiv; eine Taste oeffnet das Menue sofort.", EFI_ATTR_DIM);

    if (g_settings.AutoBoot && g_settings.BootDelay > 0) {
        UINT32 remaining = g_settings.BootDelay;
        int user_interrupted = 0;
        for (;;) {
            CHAR16 countdown[96];
            UINTN index = 0;
            const CHAR16 *prefix = u"Auto-Start in ";
            if (read_key_nonblocking(&key) == EFI_SUCCESS) {
                user_interrupted = 1;
                break;
            }
            if (remaining == 0) {
                break;
            }
            copy_text(countdown, sizeof(countdown) / sizeof(countdown[0]), prefix);
            index = wstrlen(countdown);
            if (remaining >= 10) {
                countdown[index++] = (CHAR16)('0' + (remaining / 10));
            }
            countdown[index++] = (CHAR16)('0' + (remaining % 10));
            copy_text(
                countdown + index,
                sizeof(countdown) / sizeof(countdown[0]) - index,
                u" s - Taste druecken fuer Setup"
            );
            draw_menu(countdown, EFI_ATTR_ACCENT);
            remaining--;
            g_bs->Stall(1000000);
        }
        if (user_interrupted) {
            draw_menu(u"Menue aktiv.", EFI_ATTR_DIM);
        } else {
            serial_write("NWOS setup: auto boot\n");
            g_selected = 0;
            handle_selected_item();
        }
    }

    for (;;) {
        EFI_STATUS status = read_key_blocking(&key);
        if (EFI_ERROR(status)) {
            g_bs->Stall(100000);
            continue;
        }
        if (key.ScanCode == 0x01) { /* up */
            g_selected = select_next_menu_item(g_selected, -1);
            draw_menu(u"", EFI_ATTR_NORMAL);
        } else if (key.ScanCode == 0x02) { /* down */
            g_selected = select_next_menu_item(g_selected, 1);
            draw_menu(u"", EFI_ATTR_NORMAL);
        } else if (key.ScanCode == 0x04) { /* left */
            if (change_setting(g_selected)) {
                draw_menu(u"Geaendert (noch nicht gespeichert).", EFI_ATTR_ACCENT);
            }
        } else if (key.ScanCode == 0x03) { /* right */
            if (change_setting(g_selected)) {
                draw_menu(u"Geaendert (noch nicht gespeichert).", EFI_ATTR_ACCENT);
            }
        } else if (key.UnicodeChar == '\r' || key.UnicodeChar == ' ') {
            handle_selected_item();
        } else if (key.ScanCode == 0x17) { /* escape */
            g_selected = 0;
            handle_selected_item();
        }
    }
}

EFI_STATUS EFIAPI EfiMain(EFI_HANDLE image_handle, EFI_SYSTEM_TABLE *system_table)
{
    EFI_LOADED_IMAGE_PROTOCOL *loaded = 0;

    g_st = system_table;
    g_bs = system_table->BootServices;
    g_rt = system_table->RuntimeServices;
    g_image_handle = image_handle;
    g_own_path[0] = 0;

    serial_init();
    serial_write("NWOS Firmware Setup (UEFI) starting\n");

    if (g_bs == 0 || g_rt == 0 || g_st->ConOut == 0) {
        return EFI_LOAD_ERROR;
    }

    if (!EFI_ERROR(g_bs->HandleProtocol(image_handle, &g_loaded_image_guid, (VOID **)&loaded)) && loaded != 0) {
        extract_own_path(loaded);
    }

    g_bs->SetWatchdogTimer(0, 0, 0, 0);
    run_setup();
    return EFI_SUCCESS;
}
