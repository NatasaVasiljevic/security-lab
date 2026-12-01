#ifdef _MSC_VER
	#define _CRT_SECURE_NO_WARNINGS
#endif

#include <stdlib.h>
#include <stdio.h>
#include <string.h>
#include <winsock2.h>
#include <windows.h>
#include <ws2tcpip.h>
#include "conio.h"
#include "pcap.h"
#include "protocol_headers.h"

void print_raw_data(unsigned char* data, int data_length);

void print_raw_data(unsigned char* data, int data_length){
	printf("\n-------------------------------------------------------");
	for(int i = 0; i < data_length; i++){
		printf("%.2x", data[i]);
		if((i +  1) % 16 == 0)
		printf("\n\t");
	}
	printf("\n-------------------------------------------------------");
}