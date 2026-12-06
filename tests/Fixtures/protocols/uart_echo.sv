`timescale 1ns/1ps
// Synchronous 8N1 UART transceiver (TICKS_PER_BIT = 4) echoing received bytes back on TX.
module uart_echo(
    input  wire clk,
    input  wire rst_n,
    input  wire rx,
    output reg  tx
);
    // RX FSM: 0=IDLE, 1=START, 2=DATA, 3=STOP
    reg [1:0] rx_state;
    reg [2:0] rx_cnt;
    reg [2:0] rx_bit;
    reg [7:0] rx_shift;

    // TX FSM: 0=IDLE, 1=START, 2=DATA, 3=STOP
    reg [1:0] tx_state;
    reg [2:0] tx_cnt;
    reg [2:0] tx_bit;
    reg [7:0] tx_shift;

    always @(posedge clk) begin
        if (!rst_n) begin
            rx_state <= 2'd0;
            rx_cnt   <= 3'd0;
            rx_bit   <= 3'd0;
            rx_shift <= 8'd0;
            tx       <= 1'b1;
            tx_state <= 2'd0;
            tx_cnt   <= 3'd0;
            tx_bit   <= 3'd0;
            tx_shift <= 8'd0;
        end else begin
            // UART receiver
            case (rx_state)
                2'd0: begin
                    if (!rx) begin
                        rx_state <= 2'd1;
                        rx_cnt <= 3'd0;
                    end
                end
                2'd1: begin
                    if (rx_cnt == 3'd1) begin
                        if (!rx) begin
                            rx_state <= 2'd2;
                            rx_cnt <= 3'd0;
                            rx_bit <= 3'd0;
                        end else begin
                            rx_state <= 2'd0;
                        end
                    end else begin
                        rx_cnt <= rx_cnt + 3'd1;
                    end
                end
                2'd2: begin
                    if (rx_cnt == 3'd3) begin
                        rx_cnt <= 3'd0;
                        rx_shift <= {rx, rx_shift[7:1]};
                        if (rx_bit == 3'd7) begin
                            rx_state <= 2'd3;
                        end else begin
                            rx_bit <= rx_bit + 3'd1;
                        end
                    end else begin
                        rx_cnt <= rx_cnt + 3'd1;
                    end
                end
                default: begin
                    if (rx_cnt == 3'd3) begin
                        rx_state <= 2'd0;
                        // Trigger TX echo when stop bit sampled high
                        if (rx && tx_state == 2'd0) begin
                            tx_state <= 2'd1;
                            tx_cnt <= 3'd0;
                            tx_shift <= rx_shift;
                            tx <= 1'b0;
                        end
                    end else begin
                        rx_cnt <= rx_cnt + 3'd1;
                    end
                end
            endcase

            // UART transmitter (only advance if not just started on stop bit above)
            case (tx_state)
                2'd0: begin
                    if (!(rx_state == 2'd3 && rx_cnt == 3'd3 && rx))
                        tx <= 1'b1;
                end
                2'd1: begin
                    tx <= 1'b0;
                    if (tx_cnt == 3'd3) begin
                        tx_state <= 2'd2;
                        tx_cnt <= 3'd0;
                        tx_bit <= 3'd0;
                        tx <= tx_shift[0];
                    end else begin
                        tx_cnt <= tx_cnt + 3'd1;
                    end
                end
                2'd2: begin
                    tx <= tx_shift[0];
                    if (tx_cnt == 3'd3) begin
                        tx_cnt <= 3'd0;
                        tx_shift <= {1'b0, tx_shift[7:1]};
                        if (tx_bit == 3'd7) begin
                            tx_state <= 2'd3;
                            tx <= 1'b1;
                        end else begin
                            tx_bit <= tx_bit + 3'd1;
                            tx <= tx_shift[1];
                        end
                    end else begin
                        tx_cnt <= tx_cnt + 3'd1;
                    end
                end
                default: begin
                    tx <= 1'b1;
                    if (tx_cnt == 3'd3) begin
                        tx_state <= 2'd0;
                    end else begin
                        tx_cnt <= tx_cnt + 3'd1;
                    end
                end
            endcase
        end
    end
endmodule
