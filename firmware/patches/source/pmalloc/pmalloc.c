/* Dolphin Boot for Nautic: modified by the Nautic authors on 2026-12-22 (see README.md): origin notice restored. */
/*
 * Origin: pmalloc (https://github.com/tomdionysus/pmalloc). MIT License.
 *
 * Copyright 2023 Tom Cully
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this
 * software and associated documentation files (the "Software"), to deal in the Software
 * without restriction, including without limitation the rights to use, copy, modify, merge,
 * publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
 * to whom the Software is furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or
 * substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
 * INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
 * PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
 * FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
 * OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
 * DEALINGS IN THE SOFTWARE.
 */

//
// pmalloc - A Heap based memory manager
//
// Author: Tom Cully <mail@tomcully.com>
// Date: 10th Dec 2022
//
// pmalloc can be used to manage memory using a familiar malloc/free pattern in embedded 
// systems, or to manage sub-allocation within an area of memory given by the OS.
//
// To get started, call pmalloc_addblock with the address and size of the memory to be used for 
// allocation.
//

#include "pmalloc.h"
#include "../reloc.h"

void pmalloc_init(pmalloc_t *pm) {
	pm->available = NULL;
	pm->assigned = NULL;
	pm->freemem = 0;
	pm->totalmem = 0;
	pm->totalnodes = 0;
}

void pmalloc_addblock(pmalloc_t *pm, void *ptr, uint32_t size)
{
    // Ensure block alignment
    uintptr_t ptralignd = ((uintptr_t)ptr + sizeof(uintptr_t) - 1) & ~(sizeof(uintptr_t) - 1);
    size -= ptralignd - (uintptr_t)ptr;
    ptr = (void*)ptralignd;

	// Get the usable size of the block
	((pmalloc_item_t*)ptr)->size = size - sizeof(pmalloc_item_t);

	// Update freemem and totalmem
	pm->freemem += ((pmalloc_item_t*)ptr)->size;
	pm->totalmem += pm->freemem;

	// Add it to the available heap, update totalnodes
	pmalloc_item_insert(&pm->available, ptr);
	pm->totalnodes++;
}

void *pmalloc_malloc(pmalloc_t *pm, uint32_t size)
{
    // Ensure pmalloc_item alignment
    size = (size + sizeof(uintptr_t) - 1) & ~(sizeof(uintptr_t) - 1);

	// Find a suitable block
	pmalloc_item_t *current = pm->available;
	while(current != NULL && current->size < size) current = current->next;

	// If there's nothing suitable, we're either out of memory or fragged.
	if(current == NULL) return NULL;
	current->magic = 0xFEEDFACE;

	// Remove it from pm->available
	pmalloc_item_remove(&pm->available, current);

	// Add to pm->assigned
	pmalloc_item_insert(&pm->assigned, current);

	// If it's not the exact size..
	if(current->size != size) {
		// Add a free block that's the remainder size
		pmalloc_item_t *newfree = (pmalloc_item_t*)((char*)current + sizeof(pmalloc_item_t) + size);
		newfree->size = current->size - sizeof(pmalloc_item_t) - size;
		newfree->next = current->next;
		current->next = NULL;
		
		// Change pm->assigned size
		current->size = size;
		pmalloc_item_insert(&pm->available, newfree);

		// We've lost a bit of overhead making the new node
		pm->freemem -= sizeof(pmalloc_item_t);
		pm->totalnodes++;

		// Merge around newfree
		pmalloc_merge(pm, newfree);
	}

	// Reduce the amount of free memory
	pm->freemem -= current->size;

	// Return the user memory
	return ((char*)current) + sizeof(pmalloc_item_t);
}

void *pmalloc_calloc(pmalloc_t *pm, uint32_t num, uint32_t size)
{
	char *mem = pmalloc_malloc(pm, num * size);
	if(mem==NULL) return NULL;
	for(uint32_t i=0; i<num * size; i++) mem[i]=0;
	return mem;
}

void *pmalloc_realloc(pmalloc_t *pm, void *ptr, uint32_t requestedSize)
{
    // Ensure pmalloc_item alignment
    requestedSize = (requestedSize + sizeof(uintptr_t) - 1) & ~(sizeof(uintptr_t) - 1);

    // Match stdlib realloc() NULL interface
    if (ptr == NULL) return pmalloc_malloc(pm, requestedSize);

    // Get the actual pmalloc_item_t of the block
	pmalloc_item_t *node = (pmalloc_item_t*)((uintptr_t)ptr - sizeof(pmalloc_item_t));
    
    // If the requested size is equal to the current size, return the original pointer
    if (node->size == requestedSize) return ptr;

    // If the requested size is smaller:
    if (requestedSize < node->size) {
     	// If the difference is less than twice sizeof(pmalloc_item_t), it's not worth doing anything, return the original pointer
     	if(node->size - requestedSize < sizeof(pmalloc_item_t)*2) return ptr;

     	// Otherwise, create a free block for the extra space, truncate the block at the new size, and merge around it
     	pmalloc_item_t *newFree = (pmalloc_item_t*)((char*)node + sizeof(pmalloc_item_t) + requestedSize);
     	newFree->size = (node->size - requestedSize) - sizeof(pmalloc_item_t);
     	pmalloc_item_insert(&pm->available, newFree);

     	// Update free memory and node count
     	pm->freemem += (node->size - requestedSize) - sizeof(pmalloc_item_t);
     	pm->totalnodes++;

     	// Resize this block
     	node->size = requestedSize;

     	// Merge around the new free block
     	pmalloc_merge(pm, newFree);

     	// Return original pointer
     	return ptr;
    }

    // // Shortcut if we know there's not enough memory
    if (requestedSize - node->size > pmalloc_freemem(pm)) return NULL;

    // Expand the block if the requested size is larger than the current size
    if (requestedSize > node->size) {
    	// Does the next allocated block have enough space before it for this node to expand?
    	if(node->next == NULL || (char*)(node->next) > (char*)node + sizeof(pmalloc_item_t) + requestedSize) {
    		// Get the existing block of free space in between node and the next
    		pmalloc_item_t *freeBlock = (pmalloc_item_t*)((char*)node + sizeof(pmalloc_item_t) + node->size);
    		// Get the free block current size
    		uint32_t freeBlockSize = freeBlock->size;
    		// Remove that block from the free chain
    		pmalloc_item_remove(&pm->available, freeBlock);

    		// Create a new free block with the difference in size, after this node if it was resized
    		freeBlock = (pmalloc_item_t*)((char*)node + sizeof(pmalloc_item_t) + requestedSize);
    		freeBlock->size = freeBlockSize - (requestedSize - node->size);

    		// Add it to the free list
    		pmalloc_item_insert(&pm->available, freeBlock);

    		// Update the stats
    		pm->freemem -= requestedSize - node->size;
    		// pm->totalnodes stays the same, we removed one and added one

    		// Resize this block
    		node->size = requestedSize;

    		// Merge around the new free block
     		pmalloc_merge(pm, freeBlock);

    		// Return original pointer
    		return ptr;
    	};
    }

    // If all else fails, completely reallocate the block, copy its contents, and free the old block.

    // Allocate a new block with the requested size
    void *newPtr = pmalloc_malloc(pm, requestedSize);

    // Copy the data from the original block to the new block
    if (newPtr != NULL)
    {
        // Copy the data using memcpy
        for(uint32_t i = 0; i<node->size; i++) *((char*)newPtr + i) = *((char*)ptr + i);

        // Free the original block
        pmalloc_free(pm, ptr);
    }

    return newPtr;
}

void pmalloc_free(pmalloc_t *pm, void *ptr)
{
	// Match stdlib free() NULL interface
	if(ptr == NULL) return;

	// Get the node of this memory
	pmalloc_item_t *node = (pmalloc_item_t*)((uintptr_t)ptr - sizeof(pmalloc_item_t));

	// Remove it from pm->assigned
	pmalloc_item_remove(&pm->assigned, node);

	pm->freemem += node->size;

	// Add to pm->available
	pmalloc_item_insert(&pm->available, node);

	// Merge around current
	pmalloc_merge(pm, node);
}

void pmalloc_merge(pmalloc_t *pm, pmalloc_item_t* node) {
	// Scan backward for contiguous blocks
	while (node->prev != NULL && (char*)node == (char*)node->prev + sizeof(pmalloc_item_t) + node->prev->size)
		node = node->prev;

	// Scan forward and merge free blocks
	while (node->next == (pmalloc_item_t*)((char*)node + sizeof(pmalloc_item_t) + node->size)) {
		uint32_t nodesize = node->next->size + sizeof(pmalloc_item_t);
		pm->freemem += sizeof(pmalloc_item_t);
		pmalloc_item_remove(&pm->available, node->next);
		pm->totalnodes--;
		node->size += nodesize;
	}
}

uint32_t pmalloc_sizeof(pmalloc_t *pm, void *ptr) {
	// Get the actual pmalloc_item_t of the block
	pmalloc_item_t *node = (pmalloc_item_t*)((uintptr_t)ptr - sizeof(pmalloc_item_t));

	// Return its size
	return node->size;
}

uint32_t pmalloc_totalmem(pmalloc_t *pm) { return pm->totalmem; }
uint32_t pmalloc_freemem(pmalloc_t *pm) { return pm->freemem; }
uint32_t pmalloc_usedmem(pmalloc_t *pm) { return pm->totalmem - pm->freemem; }
uint32_t pmalloc_overheadmem(pmalloc_t *pm) { return pm->totalnodes * sizeof(pmalloc_item_t); }

void pmalloc_item_insert(pmalloc_item_t **root, void *ptr)
{
	// No existing root
	if(*root == NULL) {
		*root = (pmalloc_item_t*)ptr;
		(*root)->prev = NULL;
		(*root)->next = NULL;
		return;
	}

	// Where is the block in relation to the root?
	if(ptr < (void*)*root) {
		// New block before root
		pmalloc_item_t *node = (pmalloc_item_t*)ptr;
		pmalloc_item_t *oldroot = *root;
		oldroot->prev = node;
		node->next = oldroot;
		*root = node;
	} else {
		// New block within or at end of list
		pmalloc_item_t *current = *root;
		pmalloc_item_t *node = (pmalloc_item_t*)ptr;
		
		// Skip until we find the right place to insert, or the end of the list
		while(current->next != NULL && node > current->next) current = current->next;

		// We're inserting the block at...
		if(current->next == NULL) {
			// The end of list
			node->prev = current;
			current->next = node;
		} else {
			// Somewhere in the middle
			pmalloc_item_t *oldnext = current->next;

			current->next = node;
			node->prev = current;
			node->next = oldnext;
			oldnext->prev = node;
		}
	} 
}

void pmalloc_item_remove(pmalloc_item_t **root, pmalloc_item_t *node) 
{
	// Remove the node
	if(node->prev) node->prev->next = node->next;
	if(node->next) node->next->prev = node->prev;
	
	// Fixup root if the node was root
	if(node==*root) {
		if (node->prev) 
			*root = node->prev; 
		else 
			*root = node->next; 
	}

	// Clear the next and previous pointers
	node->next = NULL;
	node->prev = NULL;
}

void pmalloc_dump_stats(pmalloc_t *pm) {
	OSReport("---------------------\n");
	OSReport(" - freemem: %d\n", pm->freemem);
	OSReport(" - totalmem: %d\n", pm->totalmem);
	OSReport(" - totalnodes: %d (sizeof %d)\n", pm->totalnodes, (int)sizeof(pmalloc_item_t));
	OSReport(" - assigned:\n");
	for(pmalloc_item_t* current = pm->assigned; current != NULL; current=current->next) {
		OSReport("  - (%016llx) %016llx -> %016llx - size: %lld (%ld sys, %d usr)\n", (unsigned int)(char*)current, (unsigned int)(char*)current + sizeof(pmalloc_item_t), (unsigned int)(char*)current + current->size + sizeof(pmalloc_item_t), (unsigned int)(current->size + sizeof(pmalloc_item_t)), sizeof(pmalloc_item_t), current->size);
	} 
	OSReport(" - available:\n");
	for(pmalloc_item_t* current = pm->available; current != NULL; current=current->next) {
		OSReport("  - (%016llx) %016llx -> %016llx - size: %lld (%ld sys, %d usr)\n", (unsigned int)(char*)current, (unsigned int)(char*)current + sizeof(pmalloc_item_t), (unsigned int)(char*)current + current->size + sizeof(pmalloc_item_t), (unsigned int)(current->size + sizeof(pmalloc_item_t)), sizeof(pmalloc_item_t), current->size);
	} 

	OSReport("---------------------\n");
}

// hacks for alignment
// Note that 0xFEEDFACE is used to find the end of the block header
// and we keep searching backwards skipping 4 bytes at a time until we find it

void *pmalloc_memalign(pmalloc_t *pm, uint32_t size, uint32_t align) {
	// Allocate the memory
	void *mem = pmalloc_malloc(pm, size + align); // TODO: this can actually be (align - 4)
	if (mem == NULL) return NULL;

	// Align the memory
	uintptr_t memalignd = ((uintptr_t)mem + align - 1) & ~(align - 1);

	// Fill the padding with 0xDEADBEEF
	uintptr_t offset = memalignd - (uintptr_t)mem;
	for (int i = 0; i < offset >> 2; i++)
		((uint32_t*)mem)[i] = 0xDEADBEEF;

	return (void*)memalignd;
}

void pmalloc_freealign(pmalloc_t *pm, void *ptr) {
	// Find the original pointer by searching backwards
	uintptr_t ptralignd = (uintptr_t)ptr;
	while (((uint32_t*)(ptralignd - sizeof(uint32_t)))[0] != 0xFEEDFACE) // TODO: create a jmp half-word like (0xCAFE0000 | 0x0010)
		ptralignd -= sizeof(uint32_t);

	// Set pointer
	void *mem = (void*)ptralignd;

	// Free the memory
	pmalloc_free(pm, mem);
}
