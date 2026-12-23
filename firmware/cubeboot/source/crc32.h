/* Dolphin Boot for Nautic: modified by the Nautic authors on 2026-12-22 (see README.md): origin notice restored. */
/* Origin: libcsp; notice and licence in crc32.c. */
#include <stdint.h>

/**
   @file
   CRC32 support.
*/

/**
   Calculate checksum for a given memory area.
   @param[in] addr memory address
   @param[in] length length of memory to do checksum on
   @return checksum
*/
uint32_t csp_crc32_memory(const uint8_t * addr, uint32_t length);
