/*
 * PCG Random Number Generation for C.
 *
 * Copyright 2014-2019 Melissa O'Neill <oneill@pcg-random.org>,
 *                     and the PCG Project contributors.
 *
 * SPDX-License-Identifier: (Apache-2.0 OR MIT)
 *
 * Licensed under the Apache License, Version 2.0 (provided in
 * LICENSE-APACHE.txt and at http://www.apache.org/licenses/LICENSE-2.0)
 * or under the MIT license (provided in LICENSE-MIT.txt and at
 * http://opensource.org/licenses/MIT), at your option. This file may not
 * be copied, modified, or distributed except according to those terms.
 *
 * Distributed on an "AS IS" BASIS, WITHOUT WARRANTY OF ANY KIND, either
 * express or implied.  See your chosen license for details.
 *
 * For additional information about the PCG random number generation scheme,
 * visit http://www.pcg-random.org/.
 */

/*
 * Origin: pcg-c (https://github.com/imneme/pcg-c), revision 83252d9, include/pcg_variants.h.
 * Used here under the MIT license, one of the two that the header above offers;
 * its text is in LICENSE-PCG-MIT.txt.
 * Dolphin Boot for Nautic: modified by the Nautic authors on 2026-12-22 (see
 * README.md): only the pcg32 functions, as ordinary functions, without the
 * variants for other compilers.
 */

#ifndef PCG_BASIC_H_INCLUDED
#define PCG_BASIC_H_INCLUDED 1

#include <inttypes.h>

struct pcg_state_setseq_64 {
    uint64_t state;
    uint64_t inc;
};

typedef struct pcg_state_setseq_64      pcg32_random_t;

#define PCG_STATE_SETSEQ_64_INITIALIZER                                        \
    { 0x853c49e6748fea9bULL, 0xda3e39cb94b95bdbULL }
#define PCG32_INITIALIZER       PCG_STATE_SETSEQ_64_INITIALIZER
#define pcg32_random_r                  pcg_setseq_64_xsh_rr_32_random_r
#define pcg32_boundedrand_r             pcg_setseq_64_xsh_rr_32_boundedrand_r
#define pcg32_srandom_r                 pcg_setseq_64_srandom_r

void pcg_setseq_64_srandom_r(struct pcg_state_setseq_64* rng,
                                    uint64_t initstate, uint64_t initseq);
void pcg32_srandom(uint64_t seed, uint64_t seq);
uint32_t
pcg_setseq_64_xsh_rr_32_random_r(struct pcg_state_setseq_64* rng);
uint32_t pcg32_random(void);
uint32_t
pcg_setseq_64_xsh_rr_32_boundedrand_r(struct pcg_state_setseq_64* rng,
                                      uint32_t bound);
uint32_t pcg32_boundedrand(uint32_t bound);

#endif // PCG_BASIC_H_INCLUDED
